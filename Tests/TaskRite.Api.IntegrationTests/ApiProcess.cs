using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using TaskRite.TestIsolation;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

/// <summary>The compiled API as a process of its own, started through Program.cs like in production.</summary>
internal sealed class ApiProcess : IAsyncDisposable
{
    public const string KeyId = "synthetic-process";

    private readonly Process _process;
    private readonly DirectoryInfo _storage;
    private readonly Task<string> _output;
    private readonly Task<string> _errors;

    private ApiProcess(Process process, DirectoryInfo storage, HttpClient http)
    {
        _process = process;
        _storage = storage;
        _output = process.StandardOutput.ReadToEndAsync();
        _errors = process.StandardError.ReadToEndAsync();
        Http = http;
    }

    public HttpClient Http { get; }

    /// <summary>Starts the API and returns when it reports that it is ready.</summary>
    public static async Task<ApiProcess> StartAsync(string connectionString, Dictionary<string, string?> settings)
    {
        await using (var connection = new SqlConnection(connectionString))
        {
            DockerTestEnvironment.Validate(connectionString);
            await connection.OpenAsync();
            await DockerTestEnvironment.VerifyActualAsync(connection);
        }

        var storage = Directory.CreateTempSubdirectory("TaskRite_ApiProcess_");
        var address = $"http://127.0.0.1:{FreePort()}";
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = storage.FullName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "TaskRite.Api.dll"));
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Testing";
        start.Environment["DOTNET_ENVIRONMENT"] = "Testing";
        start.Environment["ASPNETCORE_URLS"] = address;
        foreach (var (key, value) in DefaultSettings(connectionString, storage.FullName).Concat(settings))
            start.Environment[key.Replace(":", "__")] = value;

        var http = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(15) };
        var api = new ApiProcess(Process.Start(start)!, storage, http);
        try
        {
            await api.WaitUntilReadyAsync();
            return api;
        }
        catch
        {
            await api.DisposeAsync();
            throw;
        }
    }

    /// <summary>Returns the HTTP status and the state of the "schema" check.</summary>
    public async Task<(HttpStatusCode Status, string? Schema)> ReadinessAsync()
    {
        using var response = await Http.GetAsync("/health/ready");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (response.StatusCode, body.RootElement.GetProperty("checks").GetProperty("schema").GetProperty("status").GetString());
    }

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        await StopAsync();
        _process.Dispose();
        _storage.Delete(recursive: true);
    }

    private static Dictionary<string, string?> DefaultSettings(string connectionString, string storage)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = connectionString,
            ["ConnectionStrings:Dashboard"] = connectionString,
            ["Deployment:Mode"] = "SaaS",
            ["Messaging:Provider"] = "Direct",
            ["Database:Readiness:MigrationsDirectory"] = MigratedDatabase.MigrationsDirectory,
            ["CalendarReminders:Enabled"] = "false",
            ["TaskDueDateReminders:Enabled"] = "false",
            ["SprintCompletion:Enabled"] = "false",
            ["CLOUDFLARE_TURN_ENABLED"] = "false",
            ["FileStorage:RootPath"] = storage,
            ["Jwt:SecretKey"] = SyntheticKey("Jwt"),
            ["Jwt:Issuer"] = "api-process-tests",
            ["Jwt:Audience"] = "api-process-tests",
            ["GitLab:TokenProtection:EncryptionKey"] = SyntheticKey("GitLab"),
            ["AdminAuth:RequireMfa"] = "true",
            ["AdminAuth:MfaSecretProtection:EncryptionKey"] = SyntheticKey("AdminMfa")
        };
        foreach (var purpose in new[] { "LoginOtp", "RecoverySecrets", "RefreshTokens" })
        {
            settings[$"Auth:{purpose}:ActiveKeyId"] = KeyId;
            settings[$"Auth:{purpose}:Keys:{KeyId}"] = SyntheticKey(purpose);
        }
        return settings;
    }

    /// <summary>The same key in every process of a test run, so that a second process can read what the first one stored.</summary>
    private static string SyntheticKey(string purpose)
        => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("Synthetic test key, never for production: " + purpose)));

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private async Task WaitUntilReadyAsync()
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(100);
        var lastAnswer = "The API does not listen yet.";
        while (DateTimeOffset.UtcNow < deadline && !_process.HasExited)
        {
            try
            {
                using var response = await Http.GetAsync("/health/ready");
                if (response.StatusCode == HttpStatusCode.OK)
                    return;
                lastAnswer = await response.Content.ReadAsStringAsync();
            }
            catch (HttpRequestException)
            {
                // Nothing listens on the port while the process starts.
            }
            await Task.Delay(500);
        }

        await StopAsync();
        var log = await _output + await _errors;
        Assert.Fail($"The API did not become ready: {lastAnswer}\n{log[^Math.Min(log.Length, 6000)..]}");
    }

    private async Task StopAsync()
    {
        if (!_process.HasExited)
            _process.Kill(entireProcessTree: true);
        await _process.WaitForExitAsync();
    }
}
