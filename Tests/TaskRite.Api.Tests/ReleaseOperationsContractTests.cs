using System.Text.Json;
using TaskRite.Api.Infrastructure.Common.HealthChecks;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class ReleaseOperationsContractTests
{
    private static readonly string RepositoryRoot = LocateRepositoryRoot();

    [Fact]
    public void Package_script_builds_canonical_release_shape_and_checksums()
    {
        var script = ReadSource("scripts", "package-release.ps1");

        Assert.Contains("dotnet publish \"TaskRite.Api.csproj\"", script);
        Assert.Contains("TaskRite.DatabaseMigrator.csproj", script);
        Assert.Contains("database\\migrations", script);
        Assert.Contains("config\\env.example", script);
        Assert.Contains("docs\\operations", script);
        Assert.Contains("checksums.sha256", script);
        Assert.Contains("Compress-Archive", script);
        Assert.Contains("ExpectedSchemaMigration", script);
        Assert.Contains("WebPath is required", script);
        Assert.Contains("wwwroot\\uploads", ReadSource("TaskRite.Api.csproj"));
        Assert.Contains("artifacts\\**", ReadSource("TaskRite.Api.csproj"));
    }

    [Fact]
    public void Docker_image_builds_with_the_sdk_of_this_repository()
    {
        var sdk = JsonDocument.Parse(ReadSource("global.json")).RootElement.GetProperty("sdk").GetProperty("version").GetString();

        Assert.Contains($"FROM mcr.microsoft.com/dotnet/sdk:{sdk} AS build", ReadSource("Dockerfile"));
    }

    [Theory]
    [InlineData("\\.env")]
    [InlineData("appsettings\\.Production\\.json")]
    [InlineData("\\.pfx")]
    [InlineData("\\.pem")]
    [InlineData("\\.bak")]
    [InlineData("uploads")]
    [InlineData("secrets\\.json")]
    public void Package_script_rejects_sensitive_release_file_names(string pattern)
    {
        var script = ReadSource("scripts", "package-release.ps1");

        Assert.Contains(pattern, script);
    }

    [Fact]
    public void Release_package_job_is_gitlab_canonical_and_depends_on_integration_tests()
    {
        var ci = ReadSource(".gitlab-ci.yml");

        Assert.Contains("  - package", ci);
        Assert.Contains("release_package:", ci);
        Assert.Contains("backend_integration_tests", ci);
        Assert.Contains("scripts/ci-release-package.ps1", ci);
        var wrapper = ReadSource("scripts", "ci-release-package.ps1");
        Assert.Contains("package-release.ps1", wrapper);
        Assert.Contains("npm.cmd ci", wrapper);
        Assert.Contains("playwright install chromium", wrapper);
        Assert.Contains("taskrite-release-windows", ci);
        Assert.Contains("TASKRITE_RELEASE_RUNNER_READY", ci);
        Assert.Contains("artifacts/release/*.zip", ci);
    }

    [Fact]
    public void Gitlab_pipeline_has_lightweight_tracked_secret_guard_before_integration_package()
    {
        var ci = ReadSource(".gitlab-ci.yml");

        Assert.Contains("secret_hygiene:", ci);
        Assert.Contains("git ls-files", ci);
        Assert.Contains("appsettings\\.Production\\.json", ci);
        Assert.Contains("backend_integration_tests:", ci);
        Assert.Contains("secret_hygiene", ci);
    }

    [Fact]
    public void Gitignore_blocks_runtime_secrets_without_blocking_examples()
    {
        var gitignore = ReadSource(".gitignore");

        Assert.Contains(".env.*", gitignore);
        Assert.Contains("!.env.example", gitignore);
        Assert.Contains("*.key", gitignore);
        Assert.Contains("*.pem", gitignore);
        Assert.Contains("*.pfx", gitignore);
        Assert.Contains("appsettings.Production.json", gitignore);
        Assert.Contains("*.bak", gitignore);
    }

    [Fact]
    public void Forwarded_headers_require_explicit_proxy_or_network_trust()
    {
        var program = ReadSource("Program.cs");
        var extensions = ReadSource("Extensions", "NetworkExtensions.cs");
        var envExample = ReadSource("config", "env.example");

        Assert.Contains("AddTaskRiteForwardedHeaders(builder.Configuration)", program);
        Assert.Contains("ReverseProxy:TrustedProxies", extensions);
        Assert.Contains("ReverseProxy:TrustedNetworks", extensions);
        Assert.Contains("options.KnownProxies.Clear()", extensions);
        // .NET 10 renamed KnownNetworks to KnownIPNetworks.
        Assert.Contains("options.KnownIPNetworks.Clear()", extensions);
        Assert.Contains("IPAddress.Loopback", extensions);
        Assert.Contains("TryParseCidr", extensions);
        Assert.Contains("ReverseProxy__TrustedProxies__0", envExample);
        Assert.Contains("ReverseProxy__TrustedNetworks__0", envExample);
    }

    [Fact]
    public void Backup_script_uses_sql_server_backup_checksum_and_verifyonly()
    {
        var script = ReadSource("scripts", "backup-database.ps1");

        Assert.Contains("BACKUP DATABASE", script);
        Assert.Contains("WITH COPY_ONLY, INIT, CHECKSUM", script);
        Assert.Contains("RESTORE VERIFYONLY", script);
        Assert.Contains("TaskRite_${safeDatabase}_${safeVersion}_${timestamp}.bak", script);
        Assert.Contains("master", script);
        Assert.Contains("tempdb", script);
        Assert.Contains("SqlcmdArgs", script);
    }

    [Fact]
    public void Restore_script_requires_force_and_verifies_backup_before_operator_restore()
    {
        var script = ReadSource("scripts", "restore-database.ps1");

        Assert.Contains("-not $Force", script);
        Assert.Contains("Restore is destructive", script);
        Assert.Contains("RESTORE VERIFYONLY", script);
        Assert.Contains("TargetDatabaseName", script);
        Assert.Contains("master", script);
        Assert.Contains("tempdb", script);
    }

    [Fact]
    public void Restore_script_replaces_the_database_without_dropping_it_and_opens_it_again_after_a_failure()
    {
        var script = ReadSource("scripts", "restore-database.ps1");
        string[] order =
        [
            "$verifyQuery = \"RESTORE VERIFYONLY",
            "$restoreQuery = @\"",
            "SET SINGLE_USER WITH ROLLBACK IMMEDIATE",
            "RECOVERY, REPLACE, CHECKSUM",
            "EXEC sys.sp_executesql @RestoreSql;",
            "$multiUserQuery",
            "IF @RestoreError <> 0",
            "-Q $restoreQuery",
            "-Q $multiUserQuery",
            "throw \"Restore failed"
        ];

        Assert.DoesNotContain("DROP DATABASE", script);
        Assert.Contains("SET MULTI_USER WITH ROLLBACK IMMEDIATE", script);
        // Every file of the backup gets a MOVE, not only the first of each kind.
        Assert.DoesNotContain("SELECT TOP 1 LogicalName", script);
        var position = 0;
        foreach (var step in order)
        {
            position = script.IndexOf(step, position, StringComparison.Ordinal);
            Assert.True(position >= 0, $"Missing or out of order: {step}");
        }
    }

    [Fact]
    public void Api_publish_includes_migrations_for_schema_readiness()
    {
        var project = ReadSource("TaskRite.Api.csproj");

        Assert.Contains("database\\migrations\\*.sql", project);
        Assert.Contains("CopyToPublishDirectory", project);
    }

    [Fact]
    public void Ready_health_registers_schema_migration_check()
    {
        var extensions = ReadSource("Extensions", "HealthCheckExtensions.cs");

        Assert.Contains("AddCheck<SchemaMigrationHealthCheck>(\"schema\"", extensions);
        Assert.Contains("tags: new[] { \"ready\" }", extensions);
    }

    [Fact]
    public void Schema_readiness_reports_unhealthy_when_history_missing()
    {
        var result = SchemaMigrationHealthCheck.Evaluate(null, "0001_current_integration_schema_baseline");

        Assert.False(result.IsHealthy);
        Assert.Contains("not initialized", result.Description);
    }

    [Fact]
    public void Schema_readiness_reports_unhealthy_when_database_is_behind()
    {
        var result = SchemaMigrationHealthCheck.Evaluate("0001_current_integration_schema_baseline", "0002_next");

        Assert.False(result.IsHealthy);
        Assert.Contains("out of date", result.Description);
    }

    [Fact]
    public void Schema_readiness_reports_healthy_when_database_is_current_or_newer()
    {
        var result = SchemaMigrationHealthCheck.Evaluate("0002_next", "0001_current_integration_schema_baseline");

        Assert.True(result.IsHealthy);
    }

    [Fact]
    public void Schema_readiness_reports_unhealthy_when_orders_table_is_missing()
    {
        var result = SchemaMigrationHealthCheck.Evaluate(
            "0003_complete_current_schema",
            "0003_complete_current_schema",
            new[] { "dbo.Orders" });

        Assert.False(result.IsHealthy);
        Assert.Contains("missing required objects or columns", result.Description);
    }

    [Fact]
    public void Schema_readiness_reports_unhealthy_when_orders_provider_code_is_missing()
    {
        var result = SchemaMigrationHealthCheck.Evaluate(
            "0003_complete_current_schema",
            "0003_complete_current_schema",
            new[] { "dbo.Orders.ProviderCode" });

        Assert.False(result.IsHealthy);
        Assert.Contains("missing required objects or columns", result.Description);
    }

    [Fact]
    public void Schema_readiness_reports_healthy_when_migration_and_contract_are_current()
    {
        var result = SchemaMigrationHealthCheck.Evaluate(
            "0003_complete_current_schema",
            "0003_complete_current_schema",
            Array.Empty<string>());

        Assert.True(result.IsHealthy);
    }

    [Fact]
    public void Operations_docs_define_release_and_recovery_runbooks()
    {
        var release = ReadSource("docs", "operations", "release.md");
        var recovery = ReadSource("docs", "operations", "disaster-recovery.md");

        Assert.Contains("RESTORE VERIFYONLY", release);
        Assert.Contains("maintenance-window", release);
        Assert.Contains("restore the database backup", release);
        Assert.Contains("GitLab:TokenProtection:EncryptionKey", recovery);
        Assert.Contains("restore-drill.md", recovery);
        Assert.Contains("off-host", recovery);
    }

    private static string ReadSource(params string[] segments)
    {
        return File.ReadAllText(Path.Combine(new[] { RepositoryRoot }.Concat(segments).ToArray()));
    }

    private static string LocateRepositoryRoot()
    {
        var configuredRoot = Environment.GetEnvironmentVariable("TASKRITE_REPOSITORY_ROOT");
        if (!string.IsNullOrWhiteSpace(configuredRoot) && File.Exists(Path.Combine(configuredRoot, "TaskRite.Api.sln")))
        {
            return configuredRoot;
        }

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "TaskRite.Api.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate TaskRite.Api.sln from the test output directory.");
    }
}
