using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;

namespace TaskRite.TestIsolation;

// Test assembly support only. A boolean, hostname, catalog name, or environment
// connection string alone can never open this gate. The immutable run image
// contains the authority key; the host signs the actual PID/namespace/artifact.
public static class DockerTestEnvironment
{
    private static DockerGrant? admitted;
    private static readonly HashSet<string> children = new(StringComparer.Ordinal);

    public static DockerGrant Require()
    {
        if (admitted is not null)
        {
            DockerAdmission.EnsureCurrent(admitted);
            return admitted;
        }
        if (!OperatingSystem.IsLinux() || !File.Exists("/.dockerenv"))
            throw new InvalidOperationException("BLOCKED_ENVIRONMENT:NATIVE_EGRESS_SANDBOX_UNAVAILABLE");
        var run = Environment.GetEnvironmentVariable("TASKRITE_DOCKER_TEST_RUN") ?? "";
        var role = Environment.GetEnvironmentVariable("TASKRITE_DOCKER_TEST_ROLE") ?? "";
        if (role is not ("integration" or "migrator" or "bootstrap" or "admission-probe"))
            throw new InvalidOperationException("BLOCKED_SAFETY:TEST_ROLE_REQUIRED");
        try
        {
            admitted = DockerAdmission.Require("/tmp/admission.json", run, role);
        }
        catch (Exception e) when (e is IOException or CryptographicException)
        {
            throw new InvalidOperationException("BLOCKED_SAFETY:SIGNED_ADMISSION_REQUIRED", e);
        }
        return admitted;
    }

    private static string Password => Environment.GetEnvironmentVariable("TASKRITE_DOCKER_TEST_PASSWORD")
        ?? throw new InvalidOperationException("BLOCKED_SAFETY:TEST_CREDENTIAL_REQUIRED");

    public static string Login => "taskrite_test_" + Require().RunId;
    public static string RootConnection => Build(Require().Catalog).ConnectionString;

    public static string MasterConnection
    {
        get
        {
            using var root = new SqlConnection(RootConnection);
            root.Open();
            VerifyActualAsync(root).GetAwaiter().GetResult();
            return Build("master").ConnectionString;
        }
    }

    public static string FixturePath(string relative)
    {
        Require();
        var path = Path.GetFullPath(Path.Combine("/fixtures", relative));
        if (!path.StartsWith("/fixtures/", StringComparison.Ordinal))
            throw new InvalidOperationException("BLOCKED_SAFETY:FIXTURE_PATH");
        return path;
    }

    // Legacy fixtures generate their own GUID catalog names. Admission requires
    // the same signed SQL instance AND the unique current-run SQL login as owner.
    // A name matching a regex alone is never an ownership proof.
    public static string AdmitLegacyTarget(string connection)
    {
        var g = Require();
        var b = new SqlConnectionStringBuilder(connection);
        if (b.InitialCatalog == g.Catalog)
        {
            Validate(connection);
            return connection;
        }
        if (b.DataSource != "127.0.0.1,1433" || b.UserID != Login || b.Password != Password || b.IntegratedSecurity ||
           !string.IsNullOrEmpty(b.AttachDBFilename) || !string.IsNullOrEmpty(b.FailoverPartner) ||
           !Regex.IsMatch(b.InitialCatalog, "^TaskRite_OlderSchema[A-Za-z]*_[a-f0-9]{32}_Test$"))
            throw new InvalidOperationException("BLOCKED_SAFETY:LEGACY_SQL_TARGET_MISMATCH");
        lock (children)
            if (children.Contains(b.InitialCatalog))
                return connection;
        using (var root = new SqlConnection(RootConnection))
        {
            root.Open();
            VerifyActualAsync(root).GetAwaiter().GetResult();
        }
        using var master = new SqlConnection(Build("master").ConnectionString);
        master.Open();
        var owner = master.ExecuteScalar<string>(
            "SELECT SUSER_SNAME(owner_sid) FROM sys.databases WHERE name=@name",
            new { name = b.InitialCatalog });
        if (owner != Login)
            throw new InvalidOperationException("BLOCKED_SAFETY:LEGACY_DATABASE_NOT_OWNED");
        using var child = new SqlConnection(connection);
        child.Open();
        child.Execute("""
            EXEC sys.sp_addextendedproperty @name=N'TaskRiteTestRun',@value=@RunId;
            EXEC sys.sp_addextendedproperty @name=N'TaskRiteTestNonce',@value=@Nonce;
            """, new { g.RunId, g.Nonce });
        lock (children)
            children.Add(b.InitialCatalog);
        return connection;
    }

    public static bool IsOwnedLegacyTarget(string connection)
    {
        AdmitLegacyTarget(connection);
        return true;
    }

    private static SqlConnectionStringBuilder Build(string catalog) => new()
    {
        DataSource = "127.0.0.1,1433",
        InitialCatalog = catalog,
        UserID = Login,
        Password = Password,
        Encrypt = true,
        TrustServerCertificate = true,
        IntegratedSecurity = false,
        Pooling = false,
        ConnectTimeout = 10,
        PersistSecurityInfo = true
    };

    public static void Validate(string connection)
    {
        var grant = Require();
        var b = new SqlConnectionStringBuilder(connection);
        lock (children)
        {
            if (b.DataSource != "127.0.0.1,1433" || b.UserID != Login || b.Password != Password ||
                b.IntegratedSecurity || !string.IsNullOrEmpty(b.AttachDBFilename) || !string.IsNullOrEmpty(b.FailoverPartner) ||
                (b.InitialCatalog != grant.Catalog && !children.Contains(b.InitialCatalog)))
                throw new InvalidOperationException("BLOCKED_SAFETY:SQL_TARGET_OR_OWNERSHIP_MISMATCH");
        }
    }

    public static async Task VerifyActualAsync(SqlConnection c)
    {
        Validate(c.ConnectionString);
        var grant = Require();
        var actual = await c.QuerySingleAsync<(string Catalog, string Host, string Run, string Nonce)>(
            "SELECT DB_NAME(),CONVERT(nvarchar(128),SERVERPROPERTY('MachineName')),CONVERT(varchar(32),(SELECT value FROM sys.extended_properties WHERE class=0 AND name='TaskRiteTestRun')),CONVERT(varchar(64),(SELECT value FROM sys.extended_properties WHERE class=0 AND name='TaskRiteTestNonce'))");
        if (actual.Catalog != c.Database || actual.Host != grant.SqlHostname || actual.Run != grant.RunId || actual.Nonce != grant.Nonce)
            throw new InvalidOperationException("BLOCKED_SAFETY:ACTUAL_SQL_IDENTITY_MISMATCH");
    }

    public static SqlConnectionStringBuilder NewDatabaseTarget(string purpose)
    {
        var g = Require();
        if (!Regex.IsMatch(purpose, "^[A-Za-z0-9]+$"))
            throw new InvalidOperationException("BLOCKED_SAFETY:PURPOSE_REQUIRED");
        var name = $"TaskRite_Docker_{g.RunId}_{purpose}_{Guid.NewGuid():N}_Test";
        lock (children)
            children.Add(name);
        return Build(name);
    }

    public static async Task CreateDatabaseAsync(SqlConnectionStringBuilder target)
    {
        Validate(target.ConnectionString);
        if (target.InitialCatalog == Require().Catalog)
            throw new InvalidOperationException("BLOCKED_SAFETY:CHILD_REQUIRED");
        // Verify signed root identity before granting any child-catalog DDL.
        await using (var root = new SqlConnection(RootConnection))
        {
            await root.OpenAsync();
            await VerifyActualAsync(root);
        }
        var master = Build("master");
        await using var c = new SqlConnection(master.ConnectionString);
        await c.OpenAsync();
        await c.ExecuteAsync($"CREATE DATABASE [{target.InitialCatalog}]");
        await using var child = new SqlConnection(target.ConnectionString);
        await child.OpenAsync();
        var g = Require();
        await child.ExecuteAsync("""
            EXEC sys.sp_addextendedproperty @name=N'TaskRiteTestRun',@value=@RunId;
            EXEC sys.sp_addextendedproperty @name=N'TaskRiteTestNonce',@value=@Nonce;
            """, new { g.RunId, g.Nonce });
    }

    public static async Task DropDatabaseAsync(SqlConnectionStringBuilder target)
    {
        Validate(target.ConnectionString);
        if (target.InitialCatalog == Require().Catalog)
            throw new InvalidOperationException("BLOCKED_SAFETY:CHILD_REQUIRED");
        await using (var child = new SqlConnection(target.ConnectionString))
        {
            await child.OpenAsync();
            await VerifyActualAsync(child);
        }
        await using var master = new SqlConnection(Build("master").ConnectionString);
        await master.OpenAsync();
        await master.ExecuteAsync($"""
            ALTER DATABASE [{target.InitialCatalog}]
            SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
            DROP DATABASE [{target.InitialCatalog}]
            """);
        lock (children)
            children.Remove(target.InitialCatalog);
    }
}
