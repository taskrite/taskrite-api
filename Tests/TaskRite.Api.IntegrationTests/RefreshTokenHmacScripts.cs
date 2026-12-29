using Dapper;
using Microsoft.Data.SqlClient;
using TaskRite.TestIsolation;

namespace TaskRite.Api.IntegrationTests;

/// <summary>Runs the scripts of database/optional/refresh-token-hmac the way their README describes.</summary>
internal static class RefreshTokenHmacScripts
{
    private const string ScriptDirectory = "/work/database/optional/refresh-token-hmac/";

    public static async Task InstallAsync(SqlConnection sql, string keyId)
    {
        await DockerTestEnvironment.VerifyActualAsync(sql);
        var activeSessions = await sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.RefreshTokens WHERE IsRevoked = 0");

        await RunAsync(sql, "00_check_schema.sql");
        await RunAsync(sql, "01_count_sessions.sql");
        await RunAsync(
            sql,
            "02_end_old_sessions.sql",
            ("@ApproveRevoke bit=0", "@ApproveRevoke bit=1"),
            ("@ExpectedUnrevokedSha bigint=NULL", $"@ExpectedUnrevokedSha bigint={activeSessions}"));
        await RunAsync(sql, "03_create_unique_index.sql");
        await RunAsync(sql, "04_create_policy.sql");
        await RunAsync(sql, "05_set_active_key.sql", ("@ActiveKeyId varchar(8000)=NULL", $"@ActiveKeyId varchar(8000)='{keyId}'"));
        await RunAsync(
            sql,
            "06_require_hmac.sql",
            ("@ExpectedActiveKeyId varchar(8000)=NULL", $"@ExpectedActiveKeyId varchar(8000)='{keyId}'"));
        await RunAsync(sql, "07_verify.sql");
    }

    private static async Task RunAsync(SqlConnection sql, string script, params (string Placeholder, string Value)[] values)
    {
        var text = await File.ReadAllTextAsync(ScriptDirectory + script);
        if (text.Contains("@ExpectedDatabase", StringComparison.Ordinal))
        {
            text = Fill(text, "N'<database name>'", $"N'{sql.Database}'");
            text = Fill(text, "@TestedOnACopy bit=0, @ApiStopped bit=0", "@TestedOnACopy bit=1, @ApiStopped bit=1");
        }
        foreach (var (placeholder, value) in values)
            text = Fill(text, placeholder, value);
        await sql.ExecuteAsync(text, commandTimeout: 120);
    }

    private static string Fill(string script, string placeholder, string value)
        => script.Contains(placeholder, StringComparison.Ordinal)
            ? script.Replace(placeholder, value)
            : throw new InvalidOperationException($"The script has no '{placeholder}'.");
}
