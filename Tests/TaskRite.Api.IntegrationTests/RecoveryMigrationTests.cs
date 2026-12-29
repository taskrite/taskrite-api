using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;
using TaskRite.TestIsolation;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public sealed class RecoveryMigrationTests
{
    [Fact]
    public async Task Additive_replay_transaction_rollback_reapply_and_schema_drift_preserve_legacy_rows()
    {
        var target = DockerTestEnvironment.NewDatabaseTarget("RecoverySchema");
        await DockerTestEnvironment.CreateDatabaseAsync(target);
        try
        {
            var fixture = SqlServerIntegrationFixture.ForOwnedDocker(target.ConnectionString);
            await using var c = await fixture.OpenConnectionAsync();
            await c.ExecuteAsync("""
                CREATE TABLE dbo.Password_Reset_Tokens(ID bigint PRIMARY KEY,Code nvarchar(6) NOT NULL,
                    Reset_Token varchar(128) NULL);
                INSERT dbo.Password_Reset_Tokens
                VALUES(1,'813429','synthetic-legacy-token')
                """);
            var script = await File.ReadAllTextAsync("/work/database/migrations/0056_recovery_secret_fingerprints.sql");
            async Task Apply(bool commit = true)
            {
                await using var tx = c.BeginTransaction();
                foreach (var batch in Regex.Split(script, @"(?im)^\s*GO\s*$"))
                    if (!string.IsNullOrWhiteSpace(batch))
                        await c.ExecuteAsync(batch, transaction: tx);
                if (commit)
                    await tx.CommitAsync();
                else
                    await tx.RollbackAsync();
            }
            await Apply(false);
            Assert.Equal(0, await c.ExecuteScalarAsync<int>("""
                SELECT COUNT(*)
                FROM sys.columns
                WHERE object_id=OBJECT_ID('dbo.Password_Reset_Tokens') AND name='CodeFingerprint'
                """));
            await Apply();
            await Apply();
            Assert.Equal("813429", await c.ExecuteScalarAsync<string>("SELECT Code FROM dbo.Password_Reset_Tokens WHERE ID=1"));
            Assert.Equal(
                "synthetic-legacy-token",
                await c.ExecuteScalarAsync<string>("SELECT Reset_Token FROM dbo.Password_Reset_Tokens WHERE ID=1"));
            Assert.Equal(1, await c.ExecuteScalarAsync<int>("""
                SELECT COUNT(*)
                FROM dbo.Password_Reset_Tokens
                WHERE CodeFingerprint IS NULL AND ResetTokenFingerprint IS NULL
                """));
            await c.ExecuteAsync("ALTER TABLE dbo.Password_Reset_Tokens DROP COLUMN CodeFingerprint,ResetTokenFingerprint");
            await Apply();
            await c.ExecuteAsync("""
                ALTER TABLE dbo.Password_Reset_Tokens
                ALTER COLUMN CodeFingerprint varchar(127) COLLATE Latin1_General_100_BIN2 NULL
                """);
            Assert.Equal(51056, (await Assert.ThrowsAsync<SqlException>(() => Apply())).Number);
            Assert.Equal(
                "synthetic-legacy-token",
                await c.ExecuteScalarAsync<string>("SELECT Reset_Token FROM dbo.Password_Reset_Tokens WHERE ID=1"));
        }
        finally
        {
            await DockerTestEnvironment.DropDatabaseAsync(target);
        }
    }
}
