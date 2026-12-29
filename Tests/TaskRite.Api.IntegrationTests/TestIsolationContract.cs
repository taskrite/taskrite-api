using System.Data.Common;
using System.Text.RegularExpressions;

namespace TaskRite.TestIsolation;

// Test-only. No connections, DNS, HTTP, processes or SQL statements are issued.
public static class TestIsolationContract
{
    public const string Version = "TestIsolationContract/V1";

    public static void RequireNativeSandbox()
        => DockerTestEnvironment.Require();

    public static void ValidateSqlTarget(string connectionString, string runId, string ownedCatalog, string nonce)
    {
        if (!Regex.IsMatch(runId ?? "", "^[a-f0-9]{32}$") ||
            !Regex.IsMatch(nonce ?? "", "^[a-f0-9]{64}$") ||
            ownedCatalog != $"TaskRite_Isolation_{runId}_Test")
            throw new InvalidOperationException("FAIL_ISOLATION:SQL_OWNERSHIP_REQUIRED");
        var b = new DbConnectionStringBuilder();
        try
        {
            b.ConnectionString = connectionString;
        }
        catch
        {
            throw new InvalidOperationException("FAIL_ISOLATION:INVALID_SQL_TARGET");
        }
        // Strict spelling prevents duplicate aliases / overrides and attach/failover routing.
        foreach (string key in b.Keys)
            if (key.ToLowerInvariant() is not ("data source"
                or "initial catalog"
                or "integrated security"
                or "encrypt"
                or "trustservercertificate"
                or "connect timeout"))
                throw new InvalidOperationException("FAIL_ISOLATION:SQL_OPTION_FORBIDDEN");
        if (!b.TryGetValue("Data Source", out var server) || (string)server != "(localdb)\\MSSQLLocalDB" ||
            !b.TryGetValue("Initial Catalog", out var database) || (string)database != ownedCatalog ||
            !b.TryGetValue("Integrated Security", out var integrated)
                || !string.Equals(integrated.ToString(), "true", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("FAIL_ISOLATION:SQL_INSTANCE_FORBIDDEN");
    }

    public static void ValidateActualSqlIdentity(
        bool isLocalDb,
        string actualCatalog,
        string actualNonce,
        string ownedCatalog,
        string ownedNonce)
    {
        if (!isLocalDb || actualCatalog != ownedCatalog || actualNonce != ownedNonce)
            throw new InvalidOperationException("FAIL_ISOLATION:SQL_ACTUAL_IDENTITY_MISMATCH");
    }
}
