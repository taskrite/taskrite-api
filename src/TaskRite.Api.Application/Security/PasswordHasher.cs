using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace TaskRite.Api.Application.Security;

public static class PasswordHasher
{
    private const string Prefix = "PBKDF2-SHA256";
    private const int SaltSize = 16;
    private const int KeySize = 32;
    // Keep the persisted format and successful-login rehash path backward compatible.
    private const int Iterations = 600_000;
    private const int MaxVerificationIterations = 2_000_000;

    public static string HashPassword(string password)
    {
        ArgumentNullException.ThrowIfNull(password);

        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, KeySize);
        return $"{Prefix}${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool VerifyPassword(string password, string storedHash, out bool needsRehash)
    {
        needsRehash = false;
        if (string.IsNullOrWhiteSpace(password) || string.IsNullOrWhiteSpace(storedHash))
        {
            return false;
        }

        if (storedHash.StartsWith(Prefix + "$", StringComparison.Ordinal))
        {
            return VerifyPbkdf2(password, storedHash, out needsRehash);
        }

        if (storedHash.Length != 64)
            return false;
        try
        {
            var expected = Convert.FromHexString(storedHash);
            var valid = CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(password)), expected);
            needsRehash = valid;
            return valid;
        }
        catch (FormatException) { return false; }
    }

    private static bool VerifyPbkdf2(string password, string storedHash, out bool needsRehash)
    {
        needsRehash = false;
        var parts = storedHash.Split('$');
        if (parts.Length != 4 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var iterations)
            || iterations < 1 || iterations > MaxVerificationIterations)
        {
            return false;
        }

        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            // Bound attacker-controlled persisted fields before doing expensive KDF work.
            if (salt.Length != SaltSize || expected.Length != KeySize)
                return false;
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, KeySize);
            var valid = CryptographicOperations.FixedTimeEquals(actual, expected);
            needsRehash = valid && iterations < Iterations;
            return valid;
        }
        catch (FormatException)
        {
            return false;
        }
    }

}
