using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.UserManagement;
using TaskRite.Api.Application.UserManagement.Models;
using TaskRite.Api.Infrastructure.Auth;
using TaskRite.Api.Infrastructure.ForgotPassword;
using TaskRite.TestIsolation;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

[Collection("Realtime")]
public sealed class AccountInputStorageIntegrationTests
{
    const string Password = "Synthetic#Password9";

    static object Registration(string username, string email, string name = "Çağrı")
        => new
        {
            Username = username,
            Email = email,
            Password,
            Name = name,
            Surname = "Şahin",
            AccountName = "Synthetic storage",
            WorkspaceName = ""
        };

    static async Task Expect(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"Expected {(int)expected}, got {(int)response.StatusCode}: {text}");
    }

    static IConfiguration Config(LegacyLab lab) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["ConnectionStrings:Default"] = lab.Connection,
        ["Deployment:Mode"] = "SaaS",
        ["Auth:LoginOtp:ActiveKeyId"] = "synthetic",
        ["Auth:LoginOtp:Keys:synthetic"] = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(
            "Independent synthetic login OTP key; never production")))
    }).Build();

    static async Task<(int User, int Account)> Authenticate(LegacyLab lab, HttpClient http)
    {
        var response = await http.PostAsJsonAsync("api/auth/register", Registration("storage_owner", "owner@storage.invalid"));
        await Expect(response, HttpStatusCode.OK);
        var data = await response.Content.ReadFromJsonAsync<JsonElement>();
        var token = HttpUtility.ParseQueryString(new Uri(lab.Mail.Verification["owner@storage.invalid"]).Query)["token"]!;
        await Expect(await http.GetAsync("api/auth/verify-email?token=" + Uri.EscapeDataString(token)), HttpStatusCode.OK);
        var loginResponse = await http.PostAsJsonAsync("api/auth/login", new { Username = "storage_owner", Password });
        await Expect(loginResponse, HttpStatusCode.OK); // Report the actual setup failure before attempting to read tempToken.
        var login = await loginResponse.Content.ReadFromJsonAsync<JsonElement>();
        var result = await http.PostAsJsonAsync(
            "api/auth/verify-login-otp",
            new { TempToken = login.GetProperty("tempToken").GetString(), Code = lab.Mail.Otp["owner@storage.invalid"] });
        await Expect(result, HttpStatusCode.OK);
        var auth = await result.Content.ReadFromJsonAsync<JsonElement>();
        http.DefaultRequestHeaders.Authorization = new("Bearer", auth.GetProperty("accessToken").GetString());
        http.DefaultRequestHeaders.Add("X-Account-Id", data.GetProperty("accountId").GetInt32().ToString());
        return (data.GetProperty("userId").GetInt32(), data.GetProperty("accountId").GetInt32());
    }

    [Theory]
    [InlineData("boundary-50")]
    [InlineData("over-50")]
    [InlineData("turkish")]
    [InlineData("lossy-unicode")]
    [InlineData("invalid-address")]
    [InlineData("long-name")]
    [InlineData("fresh-unicode")]
    [InlineData("utf8-byte-limit")]
    public async Task RegistrationUsesAllActualStorageTargets(string scenario)
    {
        await using var lab = await LegacyLab.CreateAsync(triggerEnabled: true);
        using var http = lab.Http();
        await using var c = new SqlConnection(lab.Connection);
        var email = scenario switch
        {
            "boundary-50" => new string('a', 34) + "@fixture.invalid",
            "over-50" => new string('a', 35) + "@fixture.invalid",
            "turkish" => "çağrı@fixture.invalid",
            "lossy-unicode" => "用户@fixture.invalid",
            "invalid-address" => "not-an-address",
            "fresh-unicode" => new string('a', 60) + "用户@fixture.invalid",
            "utf8-byte-limit" => new string('é', 21) + "@x.invalid",
            _ => "valid@fixture.invalid"
        };
        if (scenario is "fresh-unicode" or "utf8-byte-limit")
        {
            foreach (var table in new[] { "Users", "User_Profiles" })
            {
                var indexes = (await c.QueryAsync("""
                    SELECT DISTINCT i.name,i.is_unique_constraint
                    FROM sys.indexes i
                    JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id
                    JOIN sys.columns x ON x.object_id=k.object_id AND x.column_id=k.column_id
                    WHERE i.object_id=OBJECT_ID(@table) AND x.name='Mail' AND i.is_primary_key=0
                    """, new { table })).ToArray();
                foreach (var index in indexes)
                {
                    string name = index.name;
                    await c.ExecuteAsync(
                        (bool)index.is_unique_constraint
                            ? "ALTER TABLE " + table + " DROP CONSTRAINT [" + name.Replace("]", "]]") + "]"
                            : "DROP INDEX [" + name.Replace("]", "]]") + "] ON " + table);
                }
                await c.ExecuteAsync(
                    "ALTER TABLE "
                        + table
                        + " ALTER COLUMN Mail "
                        + (scenario == "fresh-unicode"
                            ? "nvarchar(254) COLLATE Turkish_CI_AS"
                            : "varchar(50) COLLATE Latin1_General_100_CI_AS_SC_UTF8")
                        + " NULL");
                foreach (var index in indexes.Where(x => (bool)x.is_unique_constraint))
                {
                    string name = index.name;
                    await c.ExecuteAsync("ALTER TABLE " + table + " ADD CONSTRAINT [" + name.Replace("]", "]]") + "] UNIQUE(Mail)");
                }
            }
        }
        var expected = scenario is "boundary-50" or "turkish" or "fresh-unicode" ? HttpStatusCode.OK : HttpStatusCode.BadRequest;
        var response = await http.PostAsJsonAsync(
            "api/auth/register",
            Registration("boundary_user", email, scenario == "long-name" ? new string('a', 1001) : "Çağrı"));
        await Expect(response, expected);
        if (expected == HttpStatusCode.OK)
        {
            Assert.Equal(email, await c.ExecuteScalarAsync<string>("SELECT Mail FROM Users WHERE Username='boundary_user'"));
            Assert.Equal(email, await c.ExecuteScalarAsync<string>("""
                SELECT Mail
                FROM User_Profiles
                WHERE User_ID=(SELECT ID FROM Users WHERE Username='boundary_user')
                """));
        }
        else
        {
            foreach (var table in new[]
            {
                "Users", "User_Profiles", "Principals", "Accounts", "AccountUsers", "Product_Invitations", "Login_OTP_Tokens",
                "RefreshTokens"
            })
                Assert.Equal(0, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM " + table));
            Assert.DoesNotContain(email, await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task InvitationAndSignupRejectUnstorableInputWithoutPartialRows()
    {
        await using var lab = await LegacyLab.CreateAsync(triggerEnabled: true);
        using var http = lab.Http();
        await using var c = new SqlConnection(lab.Connection);
        var session = await Authenticate(lab, http);
        await Expect(await http.PostAsJsonAsync("api/products", new { name = "Storage product", status = 1 }), HttpStatusCode.OK);
        var product = await c.ExecuteScalarAsync<int>(
            "SELECT ID FROM Products WHERE AccountId=@Account",
            new { session.User, session.Account });
        var longEmail = new string('a', 60) + "@fixture.invalid";
        await Expect(
            await http.PostAsJsonAsync(
                "api/products/invitations",
                new { product_id = product, invited_email = longEmail, role_name = "software_developer" }),
            HttpStatusCode.BadRequest);
        Assert.Equal(0, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Product_Invitations"));
        // Simulate a pre-existing legacy invitation; the signup transaction independently revalidates its email.
        await c.ExecuteAsync("""
            INSERT Product_Invitations(Product_ID,Invited_Email,Invited_User_Name,Invited_By_User_ID,RoleId,Status,Invite_Token,
                Token_Expiry)
            VALUES(@product,@longEmail,'Synthetic',@User,5,0,'synthetic-invite',DATEADD(day,1,GETDATE()))
            """, new { product, longEmail, session.User });
        using var anonymous = lab.Http();
        await Expect(
            await anonymous.PostAsJsonAsync(
                "api/products/invitations/accept-by-token",
                new { Token = "synthetic-invite", Username = "rejected_invitee", Name = "Test", Surname = "User", Password }),
            HttpStatusCode.BadRequest);
        Assert.Equal(0, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Users WHERE Username='rejected_invitee'"));
        Assert.Equal(1, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Principals"));
        Assert.Equal(0, await c.ExecuteScalarAsync<int>("SELECT Status FROM Product_Invitations"));
    }

    [Fact]
    public async Task RealResetGeneratorFitsLegacyCodeAndFailedResetDoesNotConsumeToken()
    {
        await using var lab = await LegacyLab.CreateAsync(triggerEnabled: true);
        using var http = lab.Http();
        await using var c = new SqlConnection(lab.Connection);
        // This owned legacy database needs the real additive recovery migration and explicit synthetic keys.
        var recoveryConfig = AccountRecoverySqlTests.Config(Config(lab));
        using (var scope = lab.Scope())
        {
            var live = scope.ServiceProvider.GetRequiredService<IConfiguration>();
            foreach (var item in recoveryConfig.GetSection("Auth:RecoverySecrets").AsEnumerable())
                if (item.Value != null)
                    live[item.Key] = item.Value;
        }
        await c.OpenAsync();
        await using (var migration = c.BeginTransaction())
        {
            var script = await File.ReadAllTextAsync("/work/database/migrations/0056_recovery_secret_fingerprints.sql");
            foreach (var batch in Regex.Split(script, @"(?im)^\s*GO\s*$"))
                if (!string.IsNullOrWhiteSpace(batch))
                    await c.ExecuteAsync(batch, transaction: migration);
            await migration.CommitAsync();
        }
        var session = await Authenticate(lab, http);
        await Expect(
            await http.PostAsJsonAsync("api/ForgotPassword/send-code", new { Email = "owner@storage.invalid" }),
            HttpStatusCode.OK);
        var code = lab.Mail.Reset["owner@storage.invalid"];
        Assert.Matches("^[0-9]{6}$", code);
        Assert.Equal(1, await c.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM Password_Reset_Tokens
            WHERE User_ID=@User AND DATALENGTH(Code)=0 AND CodeFingerprint IS NOT NULL
            """, new { session.User, session.Account }));
        var repo = new ForgotPasswordRepository(recoveryConfig);
        await Assert.ThrowsAsync<StorageValidationException>(() => repo.CreateCodeAsync(
            session.User,
            "owner@storage.invalid",
            new string('7', 7),
            DateTime.Now.AddMinutes(5)));
        Assert.Equal(
            0,
            await c.ExecuteScalarAsync<int>(
                "SELECT CONVERT(int,Is_Code_Used) FROM Password_Reset_Tokens WHERE User_ID=@User",
                new { session.User }));
        // A failed capacity validation must run before Is_Code_Used is updated.
        await c.ExecuteAsync("DROP INDEX IX_Password_Reset_Tokens_Email_Reset_Active ON Password_Reset_Tokens");
        await c.ExecuteAsync("ALTER TABLE Password_Reset_Tokens ALTER COLUMN Reset_Token varchar(5) NULL");
        await Expect(
            await http.PostAsJsonAsync("api/ForgotPassword/verify-code", new { Email = "owner@storage.invalid", Code = code }),
            HttpStatusCode.BadRequest);
        Assert.Equal(
            0,
            await c.ExecuteScalarAsync<int>(
                "SELECT CONVERT(int,Is_Code_Used) FROM Password_Reset_Tokens WHERE User_ID=@User",
                new { session.User, session.Account }));
        await c.ExecuteAsync("ALTER TABLE Password_Reset_Tokens ALTER COLUMN Reset_Token varchar(128) NULL");
        await c.ExecuteAsync("""
            CREATE INDEX IX_Password_Reset_Tokens_Email_Reset_Active ON Password_Reset_Tokens(Email,Reset_Token,Is_Reset_Used,
                Expires_At) INCLUDE(User_ID)
            WHERE Reset_Token IS NOT NULL
            """);
        var verified = await http.PostAsJsonAsync("api/ForgotPassword/verify-code", new { Email = "owner@storage.invalid", Code = code });
        await Expect(verified, HttpStatusCode.OK);
        var data = await verified.Content.ReadFromJsonAsync<JsonElement>();
        var token = data.GetProperty("resetToken").GetString()!;
        var invalidHash = "synthetic-sensitive-value" + new string('x', 1001);
        var error = await Assert.ThrowsAsync<StorageValidationException>(() => repo.CompletePasswordResetAsync(
            "owner@storage.invalid",
            token,
            invalidHash));
        Assert.DoesNotContain(invalidHash, error.Message);
        Assert.Equal(
            0,
            await c.ExecuteScalarAsync<int>(
                "SELECT CONVERT(int,Is_Reset_Used) FROM Password_Reset_Tokens WHERE User_ID=@User",
                new { session.User, session.Account }));
        await Expect(
            await http.PostAsJsonAsync(
                "api/ForgotPassword/reset-password",
                new
                {
                    Email = "owner@storage.invalid",
                    ResetToken = token,
                    NewPassword = "Replacement#Password9",
                    ConfirmPassword = "Replacement#Password9"
                }),
            HttpStatusCode.OK);
        Assert.Equal(
            0,
            await c.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM RefreshTokens WHERE UserId=@User AND IsRevoked=0",
                new { session.User, session.Account }));
    }

    [Fact]
    public async Task OversizedVerificationAndRefreshValuesDoNotMutateExistingRows()
    {
        await using var lab = await LegacyLab.CreateAsync(triggerEnabled: true);
        using var http = lab.Http();
        await using var c = new SqlConnection(lab.Connection);
        var session = await Authenticate(lab, http);
        var repo = new AuthRepository(Config(lab));
        var value = "synthetic-sensitive-value" + new string('x', 2001);
        var tokenError = await Assert.ThrowsAsync<StorageValidationException>(() => repo.EnsureEmailVerificationTokenAsync(
            session.User,
            value,
            DateTime.Now.AddDays(1)));
        Assert.DoesNotContain(value, tokenError.Message);
        Assert.Equal(
            1,
            await c.ExecuteScalarAsync<int>(
                "SELECT CONVERT(int,IsEmailVerified) FROM Users WHERE ID=@User",
                new { session.User, session.Account }));
        await repo.CreateLoginOtpAsync(session.User, "482713", "synthetic-login-request", DateTime.Now.AddMinutes(5));
        // Current production validation rejects malformed OTP before SQL storage validation.
        var malformed = await Assert.ThrowsAsync<ArgumentException>(() => repo.CreateLoginOtpAsync(
            session.User,
            "4827131",
            "another-synthetic-request",
            DateTime.Now.AddMinutes(5)));
        Assert.DoesNotContain("4827131", malformed.Message);
        Assert.Equal(0, await c.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM Login_OTP_Tokens
            WHERE Temp_Token='another-synthetic-request' OR Code IS NOT NULL
            """));
        Assert.Equal(
            0,
            await c.ExecuteScalarAsync<int>(
                "SELECT CONVERT(int,Is_Used) FROM Login_OTP_Tokens WHERE Temp_Token='synthetic-login-request'"));
        var existing = (await c.ExecuteScalarAsync<string>(
            "SELECT TOP 1 Token FROM RefreshTokens WHERE UserId=@User AND IsRevoked=0",
            new { session.User, session.Account }))!;
        var refreshError = await Assert.ThrowsAsync<InvalidOperationException>(() => repo.RotateRefreshTokenAsync(
            existing,
            value,
            DateTime.Now.AddDays(1),
            "fixture"));
        Assert.DoesNotContain(value, refreshError.Message);
        Assert.Equal(
            0,
            await c.ExecuteScalarAsync<int>("SELECT CONVERT(int,IsRevoked) FROM RefreshTokens WHERE Token=@existing", new { existing }));
    }

    [Fact]
    public async Task UserAndProfileEditsValidateMirroredColumnsBeforeMutation()
    {
        await using var lab = await LegacyLab.CreateAsync(triggerEnabled: true);
        using var http = lab.Http();
        await using var c = new SqlConnection(lab.Connection);
        var session = await Authenticate(lab, http);
        await Expect(await http.PostAsJsonAsync("api/products", new { name = "Profile product", status = 1 }), HttpStatusCode.OK);
        var product = await c.ExecuteScalarAsync<int>("SELECT ID FROM Products WHERE AccountId=@Account", new { session.Account });
        await Expect(
            await http.PutAsJsonAsync(
                $"api/UserProfiles?productId={product}",
                new { Name = new string('x', 1001), SurName = "User", Description = "unchanged" }),
            HttpStatusCode.BadRequest);
        Assert.Equal(
            "Çağrı",
            await c.ExecuteScalarAsync<string>("SELECT Name FROM User_Profiles WHERE User_ID=@User", new { session.User }));
        using var scope = lab.Scope();
        var repo = scope.ServiceProvider.GetRequiredService<IUserManagementRepository>();
        var version = await c.ExecuteScalarAsync<long>("SELECT AuthSecurityVersion FROM Users WHERE ID=@User", new { session.User });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repo.UpdateUserAsync(
            session.User,
            new UpdateUserManagementRequestDto { Mail = new string('x', 60) + "@fixture.invalid", Name = "Changed", Surname = "User" },
            session.User)); // SaaS repository can never manage instance users.
        Assert.Equal(
            "owner@storage.invalid",
            await c.ExecuteScalarAsync<string>("SELECT Mail FROM Users WHERE ID=@User", new { session.User }));
        Assert.Equal(
            "owner@storage.invalid",
            await c.ExecuteScalarAsync<string>("SELECT Mail FROM User_Profiles WHERE User_ID=@User", new { session.User }));
        Assert.Equal(
            version,
            await c.ExecuteScalarAsync<long>("SELECT AuthSecurityVersion FROM Users WHERE ID=@User", new { session.User }));
    }
}
