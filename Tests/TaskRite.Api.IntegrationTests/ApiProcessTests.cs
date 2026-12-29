using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using TaskRite.Api.Application.Security;
using TaskRite.TestIsolation;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

/// <summary>The real API process on a database built only by the migrations.</summary>
[Collection("Realtime")]
public sealed class ApiProcessTests
{
    private const string FrontendUrl = "https://web.example.com";
    private const string Password = "Synthetic#Process83";
    private const string NewPassword = "Synthetic#Replacement83";

    [Fact]
    public async Task Readiness_follows_the_migration_history_and_does_not_change_it()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        await using var sql = await SqlServerIntegrationFixture.ForOwnedDocker(database.ConnectionString).OpenConnectionAsync();
        var before = await HistoryAsync(sql);

        await using var api = await ApiProcess.StartAsync(database.ConnectionString, new() { ["App:FrontendBaseUrl"] = FrontendUrl });

        Assert.Equal((HttpStatusCode.OK, "Healthy"), await api.ReadinessAsync());
        Assert.Equal(before, await HistoryAsync(sql));

        await sql.ExecuteAsync("UPDATE dbo.SchemaMigrations SET Checksum = REPLICATE('0', 64) WHERE MigrationId LIKE '0001[_]%'");
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "Unhealthy"), await api.ReadinessAsync());
    }

    [Fact]
    public async Task Sign_in_refresh_recovery_and_chat_work_with_a_server_key()
    {
        await using var installation = await Installation.CreateAsync();
        await using var api = await installation.StartApiAsync();
        var (http, sql, tenants) = (api.Http, installation.Sql, installation.Tenants);

        var first = await installation.SignInAsync(http, tenants.ManagerAUsername);
        SignInAs(http, first.AccessToken);
        await PostAsync(http, "api/auth/verify-password", new { Password });
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("api/user-management/users")).StatusCode);

        await using (var chat = await WireClient.ConnectAsync(http.BaseAddress!, first.AccessToken))
        {
            await chat.InvokeAsync("JoinGroup", tenants.GroupAId);
            await Assert.ThrowsAnyAsync<Exception>(() => chat.InvokeAsync("JoinGroup", tenants.GroupBId));
            await ChatStaysInsideItsGroupAsync(chat, http.BaseAddress!, first.AccessToken, sql, tenants);
        }

        // A refresh token works once. Using it again ends the whole session, also for the token that replaced it.
        var rotated = await RefreshAsync(http, first.RefreshToken);
        await AssertRefreshRefusedAsync(http, first.RefreshToken);
        await AssertRefreshRefusedAsync(http, rotated.RefreshToken);

        // A password reset ends the sessions of that user, and its token works once.
        var other = await installation.SignInAsync(http, tenants.OutsiderBUsername);
        SignInAs(http, other.AccessToken);
        var recoveryCode = await installation.RequestRecoveryCodeAsync(http);
        var reset = await VerifyRecoveryCodeAsync(http, installation.RecoveryEmail, recoveryCode);
        await PostAsync(http, "api/ForgotPassword/reset-password", reset);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("api/ForgotPassword/reset-password", reset)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("api/auth/verify-password", new { Password })).StatusCode);

        // Signing out ends the session for requests and for a connection that is already open.
        var current = await installation.SignInAsync(http, tenants.ManagerAUsername);
        SignInAs(http, current.AccessToken);
        await using var open = await WireClient.ConnectAsync(http.BaseAddress!, current.AccessToken);
        await open.InvokeAsync("JoinGroup", tenants.GroupAId);
        await PostAsync(http, "api/auth/logout", new { current.RefreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("api/auth/verify-password", new { Password })).StatusCode);
        await Assert.ThrowsAnyAsync<Exception>(() => open.InvokeAsync("JoinGroup", tenants.GroupAId));

        Assert.Equal(0, await sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Login_OTP_Tokens WHERE Code IS NOT NULL"));
        Assert.Equal(
            0,
            await sql.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM dbo.Password_Reset_Tokens WHERE Code <> '' OR Reset_Token IS NOT NULL"));
    }

    [Fact]
    public async Task Sessions_and_codes_from_before_a_restart_still_work()
    {
        await using var installation = await Installation.CreateAsync();
        var tenants = installation.Tenants;
        Session session;
        string pendingSignIn, signInCode, recoveryCode;

        await using (var api = await installation.StartApiAsync())
        {
            session = await installation.SignInAsync(api.Http, tenants.ManagerAUsername);
            (pendingSignIn, signInCode) = await installation.RequestSignInCodeAsync(api.Http, tenants.ManagerAUsername);
            recoveryCode = await installation.RequestRecoveryCodeAsync(api.Http);
        }
        Assert.Equal(1, await installation.Sql.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.RefreshTokens WHERE Token LIKE @prefix + '%' AND IsRevoked = 0",
                new { prefix = $"rtf:v1:{ApiProcess.KeyId}:" }));

        await using var restarted = await installation.StartApiAsync();
        var http = restarted.Http;

        var renewed = await RefreshAsync(http, session.RefreshToken);
        SignInAs(http, renewed.AccessToken);
        await PostAsync(http, "api/auth/verify-password", new { Password });
        await PostAsync(http, "api/auth/logout", new { renewed.RefreshToken });
        await AssertRefreshRefusedAsync(http, renewed.RefreshToken);

        http.DefaultRequestHeaders.Authorization = null;
        var signedIn = await ConfirmSignInAsync(http, pendingSignIn, signInCode);
        await PostAsync(
            http,
            "api/ForgotPassword/reset-password",
            await VerifyRecoveryCodeAsync(http, installation.RecoveryEmail, recoveryCode));

        await using var chat = await WireClient.ConnectAsync(http.BaseAddress!, signedIn.AccessToken);
        await chat.InvokeAsync("JoinGroup", tenants.GroupAId);
        await ChatStaysInsideItsGroupAsync(chat, http.BaseAddress!, signedIn.AccessToken, installation.Sql, tenants);
    }

    private static async Task ChatStaysInsideItsGroupAsync(
        WireClient chat,
        Uri address,
        string accessToken,
        SqlConnection sql,
        TenantIsolationSqlFixture tenants)
    {
        static Task Send(WireClient client, int group, string text, int? replyTo = null)
            => client.InvokeAsync(
                "SendMessage",
                group,
                text,
                replyTo!,
                "quote made up by the client",
                "name made up by the client",
                "",
                "");

        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(chat, tenants.GroupBId, "to-another-company"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(
            chat,
            tenants.GroupAId,
            "reply-to-another-company",
            tenants.MessageBId));

        await using var secondTab = await WireClient.ConnectAsync(address, accessToken);
        await secondTab.InvokeAsync("JoinGroup", tenants.GroupAId);
        await Task.WhenAll(
            Send(chat, tenants.GroupAId, "from-first-tab", tenants.MessageAId),
            Send(secondTab, tenants.GroupAId, "from-second-tab", tenants.MessageAId));
        await secondTab.WaitForAsync("ReceiveMessage", "from-first-tab");
        await chat.WaitForAsync("ReceiveMessage", "from-second-tab");
        // The quoted text comes from the stored message, not from the client.
        Assert.True(chat.Has("ReceiveMessage", "hello-a"));
        Assert.False(chat.Has("ReceiveMessage", "made up by the client"));

        // A message the database refuses is not announced, and the connection goes on working.
        await sql.ExecuteAsync("ALTER TABLE dbo.ChatMessages ADD CONSTRAINT CK_Test_Refused CHECK (Message <> N'refused-by-database')");
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => Send(chat, tenants.GroupAId, "refused-by-database"));
            await Send(chat, tenants.GroupAId, "after-refusal");
            await secondTab.WaitForAsync("ReceiveMessage", "after-refusal");
            Assert.False(secondTab.Has("ReceiveMessage", "refused-by-database"));
        }
        finally
        {
            await sql.ExecuteAsync("ALTER TABLE dbo.ChatMessages DROP CONSTRAINT CK_Test_Refused");
        }

        Assert.Equal(["after-refusal", "from-first-tab", "from-second-tab"], await sql.QueryAsync<string>("""
            SELECT Message FROM dbo.ChatMessages
            WHERE Message IN (N'to-another-company', N'reply-to-another-company', N'refused-by-database', N'after-refusal')
               OR (Message IN (N'from-first-tab',
                   N'from-second-tab') AND GroupId = @GroupAId AND UserId = @ManagerAUserId AND ReplyToMessageId = @MessageAId)
            ORDER BY Message
            """, new { tenants.GroupAId, tenants.ManagerAUserId, tenants.MessageAId }));
    }

    private static Task<string?> HistoryAsync(SqlConnection sql)
        => sql.ExecuteScalarAsync<string?>("SELECT (SELECT * FROM dbo.SchemaMigrations ORDER BY MigrationId FOR JSON PATH)");

    private static void SignInAs(HttpClient http, string accessToken)
        => http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

    private static async Task<JsonElement> PostAsync(HttpClient http, string path, object body)
    {
        using var response = await http.PostAsJsonAsync(path, body);
        return await ReadAsync(response);
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.IsSuccessStatusCode,
            $"{response.RequestMessage!.RequestUri!.AbsolutePath}: {(int)response.StatusCode} {text}");
        return JsonSerializer.Deserialize<JsonElement>(text);
    }

    private static async Task<Session> ConfirmSignInAsync(HttpClient http, string tempToken, string code)
    {
        using var response = await http.PostAsJsonAsync("api/auth/verify-login-otp", new { TempToken = tempToken, Code = code });
        var session = await ReadSessionAsync(response);
        // A code works once.
        using var repeated = await http.PostAsJsonAsync("api/auth/verify-login-otp", new { TempToken = tempToken, Code = code });
        Assert.Equal(HttpStatusCode.Unauthorized, repeated.StatusCode);
        return session;
    }

    private static async Task<Session> RefreshAsync(HttpClient http, string refreshToken)
    {
        using var response = await http.PostAsJsonAsync("api/auth/refresh", new { RefreshToken = refreshToken });
        return await ReadSessionAsync(response);
    }

    private static async Task AssertRefreshRefusedAsync(HttpClient http, string refreshToken)
    {
        using var response = await http.PostAsJsonAsync("api/auth/refresh", new { RefreshToken = refreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>The access token is in the answer, the refresh token in a cookie that scripts cannot read.</summary>
    private static async Task<Session> ReadSessionAsync(HttpResponseMessage response)
    {
        const string cookieName = "taskrite_refresh_token=";
        var body = await ReadAsync(response);
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"),
            value => value.StartsWith(cookieName, StringComparison.Ordinal) && value.Split(';')[0].Length > cookieName.Length);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        return new Session(body.GetProperty("accessToken").GetString()!, Uri.UnescapeDataString(cookie.Split(';')[0][cookieName.Length..]));
    }

    private static async Task<object> VerifyRecoveryCodeAsync(HttpClient http, string email, string code)
    {
        var verified = await PostAsync(http, "api/ForgotPassword/verify-code", new { Email = email, Code = code });
        return new
        {
            Email = email,
            ResetToken = verified.GetProperty("resetToken").GetString(),
            NewPassword,
            ConfirmPassword = NewPassword
        };
    }

    private sealed record Session(string AccessToken, string RefreshToken);

    /// <summary>A migrated database with two companies, a mail server and refresh tokens that need the server key.</summary>
    private sealed class Installation(MigratedDatabase database, SqlConnection sql, TenantIsolationSqlFixture tenants, LoopbackSmtp mail)
        : IAsyncDisposable
    {
        public SqlConnection Sql => sql;
        public TenantIsolationSqlFixture Tenants => tenants;
        public string RecoveryEmail => tenants.OutsiderBUsername + "@example.test";

        public static async Task<Installation> CreateAsync()
        {
            var database = await MigratedDatabase.CreateAsync();
            var fixture = SqlServerIntegrationFixture.ForOwnedDocker(database.ConnectionString);
            var sql = await fixture.OpenConnectionAsync();
            await RefreshTokenHmacScripts.InstallAsync(sql, ApiProcess.KeyId);

            var tenants = await TenantIsolationSqlFixture.CreateAsync(fixture);
            var mail = new LoopbackSmtp();
            await sql.ExecuteAsync("""
                UPDATE dbo.Users SET Password = @hash WHERE ID IN (@ManagerAUserId, @OutsiderBUserId);
                INSERT dbo.Smtp_Settings (Host, Port, Username, Password, Enable_Ssl, From_Email, From_Name, Is_Active)
                VALUES ('127.0.0.1', @Port, 'synthetic', 'not-a-credential', 0, 'sender@example.invalid', 'Synthetic', 1);
                """, new { hash = PasswordHasher.HashPassword(Password), tenants.ManagerAUserId, tenants.OutsiderBUserId, mail.Port });
            return new Installation(database, sql, tenants, mail);
        }

        public async Task<ApiProcess> StartApiAsync()
        {
            var api = await ApiProcess.StartAsync(database.ConnectionString, new()
            {
                ["App:FrontendBaseUrl"] = FrontendUrl,
                ["Auth:RefreshTokens:Mode"] = "HmacV1"
            });
            api.Http.DefaultRequestHeaders.Add("Origin", FrontendUrl);
            return api;
        }

        public async Task<Session> SignInAsync(HttpClient http, string username)
        {
            var (tempToken, code) = await RequestSignInCodeAsync(http, username);
            return await ConfirmSignInAsync(http, tempToken, code);
        }

        public async Task<(string TempToken, string Code)> RequestSignInCodeAsync(HttpClient http, string username)
        {
            http.DefaultRequestHeaders.Authorization = null;
            var answer = await PostAsync(http, "api/auth/login", new { Username = username, Password });
            return (answer.GetProperty("tempToken").GetString()!, await mail.Code());
        }

        public async Task<string> RequestRecoveryCodeAsync(HttpClient http)
        {
            await PostAsync(http, "api/ForgotPassword/send-code", new { Email = RecoveryEmail });
            return await mail.Code();
        }

        public async ValueTask DisposeAsync()
        {
            await mail.DisposeAsync();
            await sql.DisposeAsync();
            await database.DisposeAsync();
        }
    }
}
