using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;
using TaskRite.TestIsolation;

namespace TaskRite.Api.IntegrationTests;

// Explicit trigger-enabled metadata profile, separate from the trigger-free profile.
internal static class LegacyRegressionProfile
{
    internal static async Task InstallAsync(SqlConnection connection, bool freshStorageVariant)
    {
        var target = new SqlConnectionStringBuilder(connection.ConnectionString);
        if (!DockerTestEnvironment.IsOwnedLegacyTarget(connection.ConnectionString) ||
           !Regex.IsMatch(target.InitialCatalog, "^TaskRite_OlderSchemaMembership_[a-f0-9]{32}_Test$"))
            throw new InvalidOperationException("Legacy acceptance profile requires an owned local catalog.");
        await connection.ExecuteAsync(
            await File.ReadAllTextAsync(DockerTestEnvironment.FixturePath("older-schema/tables.sql")),
            commandTimeout: 90);
        await connection.ExecuteAsync(await File.ReadAllTextAsync(DockerTestEnvironment.FixturePath("older-schema/seed.sql")));
        await connection.ExecuteAsync(await File.ReadAllTextAsync(DockerTestEnvironment.FixturePath("older-schema/seed-second-role.sql")));
        // Deliberate schema variants exercise the unchanged null predicates. Not production equivalence.
        await connection.ExecuteAsync("""
            ALTER TABLE Product_Users
            ALTER COLUMN RoleId int NULL;
            ALTER TABLE Product_Users
            ALTER COLUMN Status int NULL;
            """);
        if (freshStorageVariant)
        {
            var indexes = await connection.QueryAsync<string>("""
                SELECT DISTINCT i.name
                FROM sys.indexes i
                JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id
                JOIN sys.columns x ON x.object_id=k.object_id AND x.column_id=k.column_id
                WHERE i.object_id=OBJECT_ID('Products') AND x.name='Name' AND i.is_primary_key=0
                AND i.is_unique_constraint=0
                """);
            foreach (var name in indexes)
                await connection.ExecuteAsync("DROP INDEX [" + name.Replace("]", "]]") + "] ON Products");
            await connection.ExecuteAsync("ALTER TABLE Products ALTER COLUMN Name nvarchar(200) COLLATE Turkish_CI_AS NOT NULL;");
        }
        await CurrentRuntimeFixture.ExecuteAsync(connection, "/work/database/migrations/0085_product_soft_delete.sql");
        await InstallVerifiedTriggerAsync(connection);
    }

    internal static async Task InstallVerifiedTriggerAsync(SqlConnection connection)
    {
        var target = new SqlConnectionStringBuilder(connection.ConnectionString);
        if (!DockerTestEnvironment.IsOwnedLegacyTarget(connection.ConnectionString) ||
           !Regex.IsMatch(target.InitialCatalog, "^TaskRite_OlderSchema(Flow|Membership)_[a-f0-9]{32}_Test$"))
            throw new InvalidOperationException("Trigger fixture requires an owned local catalog.");
        var body = await File.ReadAllTextAsync(DockerTestEnvironment.FixturePath("older-schema/auth-trigger.sql"));
        var normalized = Regex.Replace(body.ToUpperInvariant(), "[ \\t\\r\\n\\[\\]]", "");
        const string prefix = "CREATEORALTERTRIGGER";
        if (!normalized.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidOperationException("Unexpected trigger source.");
        var canonical = "TRIGGER" + normalized[prefix.Length..];
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(canonical)));
        if (digest != "6092D9B64F434B65A0E311076DF2A902154D95CED193BBDE6EB6B685756E5420")
            throw new InvalidOperationException("Trigger source drift.");
        await connection.ExecuteAsync(body);
    }
}
