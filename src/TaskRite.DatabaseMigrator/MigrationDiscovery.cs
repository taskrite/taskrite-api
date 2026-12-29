using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TaskRite.DatabaseMigrator;

public static class MigrationDiscovery
{
    private static readonly Regex MigrationFileNamePattern = new(@"^\d{4}_[A-Za-z0-9_.-]+\.sql$", RegexOptions.Compiled);

    public static IReadOnlyList<MigrationFile> Discover(string migrationsDirectory)
    {
        if (!Directory.Exists(migrationsDirectory))
        {
            throw new DirectoryNotFoundException($"Migration directory was not found: {migrationsDirectory}");
        }

        return Directory.EnumerateFiles(migrationsDirectory, "*.sql", SearchOption.TopDirectoryOnly)
            .Select(path => new FileInfo(path))
            .Where(file => MigrationFileNamePattern.IsMatch(file.Name))
            .OrderBy(file => file.Name, StringComparer.Ordinal)
            .Select(file =>
            {
                var sql = File.ReadAllText(file.FullName);
                var checksum = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sql))).ToLowerInvariant();
                return new MigrationFile(Path.GetFileNameWithoutExtension(file.Name), file.FullName, sql, checksum);
            })
            .ToArray();
    }
}
