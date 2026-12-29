using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Infrastructure.Admin;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class AdminAuthAndSecretHardeningTests
{
    private static readonly string RepositoryRoot = LocateRepositoryRoot();

    [Fact]
    public void AdminAuthService_UsesDedicatedLimiterMfaAuditAndRefreshRevocation()
    {
        var service = ReadSource("src", "TaskRite.Api.Application", "Admin", "SystemAdminAuthService.cs");

        Assert.Contains("RateLimitPolicyNames.AdminLoginIdentifier", service);
        Assert.Contains("RateLimitPolicyNames.AdminLoginIp", service);
        Assert.Contains("AdminAuth:RateLimit:MaxAttempts", service);
        Assert.Contains("AdminLoginFailed", service);
        Assert.Contains("AdminLoginSucceeded", service);
        Assert.Contains("VerifyTotp", service);
        Assert.Contains("AdminAuth:RequireMfa", service);
        Assert.Contains("RevokeAllRefreshTokensAsync", service);
        Assert.Contains("Invalid admin credentials.", service);
        Assert.DoesNotContain("not found", service, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AdminRepository_LoadsMfaColumnsAndCanRevokeAllSessions()
    {
        var repository = ReadSource("src", "TaskRite.Api.Infrastructure", "Admin", "SystemAdminAuthRepository.cs");

        Assert.Contains("MfaEnabled", repository);
        Assert.Contains("MfaSecretProtected", repository);
        Assert.Contains("RevokeAllRefreshTokensAsync", repository);
        Assert.Contains("WHERE AdminUserId = @AdminId", repository);
    }

    [Fact]
    public void AdminMfaSecretProtector_EncryptsRoundTripsAndAllowsLegacyPlaintext()
    {
        var protector = new AdminMfaSecretProtector(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AdminAuth:MfaSecretProtection:EncryptionKeyId"] = "v1",
                ["AdminAuth:MfaSecretProtection:EncryptionKey"] = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray())
            })
            .Build());

        var protectedSecret = protector.Protect("JBSWY3DPEHPK3PXP");

        Assert.StartsWith("enc:v1:v1:", protectedSecret);
        Assert.DoesNotContain("JBSWY3DPEHPK3PXP", protectedSecret);
        Assert.Equal("JBSWY3DPEHPK3PXP", protector.Unprotect(protectedSecret));
        Assert.Equal("JBSWY3DPEHPK3PXP", protector.Unprotect("JBSWY3DPEHPK3PXP"));
    }

    [Fact]
    public void ProductionConfigurationGuard_RequiresMfa()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => ConfigurationGuard.Validate(BuildProductionConfig(), new FakeWebHostEnvironment()));
        Assert.Contains("AdminAuth:RequireMfa", ex.Message);
    }

    [Fact]
    public void MigrationAddsAdminMfaSchemaAndRefreshTokenRevocationIndex()
    {
        var baseMigration = ReadSource("database", "migrations", "0003_system_admin_auth_base.sql");
        var migration = ReadSource("database", "migrations", "0004_admin_mfa_webhook_secret_hardening.sql");

        Assert.Contains("CREATE TABLE dbo.System_Admin_Users", baseMigration);
        Assert.Contains("CREATE TABLE dbo.System_Admin_RefreshTokens", baseMigration);
        Assert.Contains("UX_System_Admin_Users_Username", baseMigration);
        Assert.Contains("UX_System_Admin_RefreshTokens_TokenHash", baseMigration);
        Assert.Contains("MfaEnabled", migration);
        Assert.Contains("MfaSecretProtected", migration);
        Assert.Contains("IX_System_Admin_RefreshTokens_AdminUserId_IsRevoked", migration);
    }

    private static IConfiguration BuildProductionConfig(Dictionary<string, string?>? overrides = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["Auth:LoginOtp:ActiveKeyId"] = "unit-ephemeral",
            ["Auth:LoginOtp:Keys:unit-ephemeral"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["Jwt:SecretKey"] = "0123456789012345678901234567890123456789",
            ["ConnectionStrings:Default"] = "Server=.;Database=TaskRite;Trusted_Connection=True;",
            ["ConnectionStrings:Dashboard"] = "Server=.;Database=TaskRite;Trusted_Connection=True;",
            ["GitLab:TokenProtection:EncryptionKey"] = ValidKey(),
            ["AdminAuth:RequireMfa"] = "false"
        };

        if (overrides != null)
        {
            foreach (var (key, value) in overrides)
            {
                values[key] = value;
            }
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static string ValidKey()
        => Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());

    private static string ReadSource(params string[] segments)
    {
        return File.ReadAllText(Path.Combine(new[] { RepositoryRoot }.Concat(segments).ToArray()));
    }

    private static string LocateRepositoryRoot()
    {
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

    private sealed class FakeWebHostEnvironment : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "TaskRite.Api.Tests";
        public string WebRootPath { get; set; } = string.Empty;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
