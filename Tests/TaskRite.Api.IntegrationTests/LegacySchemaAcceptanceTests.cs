using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Auth.Models;
using TaskRite.Api.Application.ForgotPassword;
using TaskRite.Api.Application.ForgotPassword.Models;
using TaskRite.Api.Application.Licensing;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Controllers;
using TaskRite.Api.Extensions;
using TaskRite.Api.Hubs;
using TaskRite.Api.Infrastructure.Billing;
using TaskRite.Api.Infrastructure.Licensing;
using TaskRite.Api.Infrastructure.Tasks;
using TaskRite.TestIsolation;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public sealed class LegacySchemaAcceptanceTests
{
    [Fact]
    public async Task NewTeamUsesRealEndpointsOnReceivedLegacyMetadata()
    {
        await using var lab = await LegacyLab.CreateAsync();
        async Task<JsonElement> Call(
            HttpClient client,
            HttpMethod method,
            string path,
            object? body = null,
            params HttpStatusCode[] accepted)
        {
            using var request = new HttpRequestMessage(method, path);
            if (body != null)
                request.Content = JsonContent.Create(body);
            using var response = await client.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(
                (accepted.Length == 0 ? new[] { HttpStatusCode.OK } : accepted).Contains(response.StatusCode),
                $"{method} {path}: {(int)response.StatusCode} {text}");
            return string.IsNullOrWhiteSpace(text) ? default : JsonSerializer.Deserialize<JsonElement>(text);
        }
        using var owner = lab.Http();
        var registered = await Call(
            owner,
            HttpMethod.Post,
            "api/auth/register",
            new
            {
                Username = "test_owner",
                Email = "owner@example.invalid",
                Password = "Synthetic#Password9",
                Name = "Çağrı",
                Surname = "Şahin",
                AccountName = "Sentetik Şirket A",
                WorkspaceName = ""
            });
        var ownerId = registered.GetProperty("userId").GetInt32();
        var account = registered.GetProperty("accountId").GetInt32();
        await using var c = new SqlConnection(lab.Connection);
        // Verification/OTP are captured from a test email boundary, never read from production.
        Assert.True(lab.Mail.Verification.TryGetValue("owner@example.invalid", out var link));
        var token = HttpUtility.ParseQueryString(new Uri(link!).Query)["token"]!;
        await Call(owner, HttpMethod.Get, "api/auth/verify-email?token=" + Uri.EscapeDataString(token));

        // Sign-in with a code.
        async Task Login(HttpClient h, string username, string email)
        {
            var login = await Call(h, HttpMethod.Post, "api/auth/login", new { Username = username, Password = "Synthetic#Password9" });
            var temp = login.GetProperty("tempToken").GetString();
            var auth = await Call(
                h,
                HttpMethod.Post,
                "api/auth/verify-login-otp",
                new { TempToken = temp, Code = lab.Mail.Otp[email] });
            h.DefaultRequestHeaders.Authorization = new("Bearer", auth.GetProperty("accessToken").GetString());
            h.DefaultRequestHeaders.TryAddWithoutValidation("Origin", "http://localhost");
        }
        await Login(owner, "test_owner", "owner@example.invalid");
        var refresh = await Call(owner, HttpMethod.Post, "api/auth/refresh", new { });
        owner.DefaultRequestHeaders.Authorization = new("Bearer", refresh.GetProperty("accessToken").GetString());

        // Registration also created the company and its free plan.
        owner.DefaultRequestHeaders.Add("X-Account-Id", account.ToString());
        var companies = await Call(owner, HttpMethod.Get, "api/workspace-accounts");
        Assert.Equal(1, await c.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM Accounts a
            JOIN AccountUsers u ON u.AccountId=a.Id
            WHERE a.Id=@account AND u.UserId=@ownerId AND u.Role='owner'
            """, new { account, ownerId }));
        Assert.Equal(1, await c.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM Subscriptions s
            JOIN Plans p ON p.Id=s.PlanId
            WHERE s.AccountId=@account AND p.Code='free' AND s.Status='active'
            """, new { account }));
        var billing = await Call(owner, HttpMethod.Get, "api/billing/current");

        // A product whose name has Turkish letters.
        var created = await Call(
            owner,
            HttpMethod.Post,
            "api/products",
            new { name = "Çağrı Şirketi Ürün İşi", description = "Türkçe metadata kabulü", status = 1 });
        var product = await c.ExecuteScalarAsync<int>("SELECT ID FROM Products WHERE AccountId=@account", new { account });
        Assert.Equal(
            "Çağrı Şirketi Ürün İşi",
            await c.ExecuteScalarAsync<string>("SELECT Name FROM Products WHERE ID=@product", new { product }));

        // A colleague joins through an invitation.
        await Call(
            owner,
            HttpMethod.Post,
            "api/products/invitations",
            new
            {
                product_id = product,
                invited_email = "member@example.invalid",
                invited_user_name = "İkinci Üye",
                role_name = "software_developer"
            });
        var invitation = await c.ExecuteScalarAsync<string>(
            "SELECT Invite_Token FROM Product_Invitations WHERE Product_ID=@product",
            new { product });
        using var member = lab.Http();
        await Call(
            member,
            HttpMethod.Post,
            "api/products/invitations/accept-by-token",
            new
            {
                Token = invitation,
                Username = "test_member",
                Name = "İkinci",
                Surname = "Üye",
                Password = "Synthetic#Password9"
            });
        await Login(member, "test_member", "member@example.invalid");
        var memberId = await c.ExecuteScalarAsync<int>("SELECT ID FROM Users WHERE Username='test_member'");
        member.DefaultRequestHeaders.Add("X-Account-Id", account.ToString());
        Assert.Equal(1, await c.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM Product_Users
            WHERE Product_ID=@product AND User_ID=@memberId AND IS_DELETED=0
            """, new { product, memberId }));

        // Each person owns at most one company.
        var companyRace = await Task.WhenAll(Enumerable.Range(1, 2)
            .Select(i => member.PostAsJsonAsync("api/workspace-accounts", new { Name = "Member company " + i })));
        Assert.Single(companyRace.Where(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Single(companyRace.Where(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(1, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Accounts WHERE OwnerUserId=@memberId", new { memberId }));
        var cat = await Call(
            owner,
            HttpMethod.Post,
            $"api/products/{product}/department-categories",
            new { Name = "Ürüne özel", Code = "TEST_CATEGORY" });
        var catId = cat.GetProperty("category").GetProperty("id").GetInt32();
        var department = await Call(
            owner,
            HttpMethod.Post,
            $"api/products/{product}/departments",
            new { Name = "Yazılım Ekibi", CategoryId = catId });
        var departmentId = department.GetProperty("department").GetProperty("id").GetInt32();
        await Call(
            owner,
            HttpMethod.Post,
            $"api/products/{product}/departments/{departmentId}/users",
            new { userId = ownerId, role = "Manager", isPrimary = true });
        await Call(
            owner,
            HttpMethod.Post,
            $"api/products/{product}/departments/{departmentId}/users",
            new { userId = memberId, role = "Member", isPrimary = true });

        // A task without a sprint.
        var column = await c.ExecuteScalarAsync<int>(
            "SELECT TOP 1 Id FROM ProductColumns WHERE ProductId=@product AND ColumnName='todo'",
            new { product });
        var principal = await c.ExecuteScalarAsync<int>("SELECT ID FROM Principals WHERE User_ID=@ownerId", new { ownerId });
        var memberPrincipal = await c.ExecuteScalarAsync<int>("SELECT ID FROM Principals WHERE User_ID=@memberId", new { memberId });
        var task = await Call(
            owner,
            HttpMethod.Post,
            "api/tasks",
            new
            {
                ProductId = product,
                Title = "İlk ortak iş",
                Description = "Sentetik",
                ProductColumnId = column,
                Priority = "medium",
                Assignee = "Çağrı Şahin",
                AssigneePrincipalId = principal,
                SprintIds = Array.Empty<int>()
            },
            HttpStatusCode.Created);
        var taskId = task.GetProperty("id").GetInt32();

        // The task goes to the colleague.
        await Call(
            owner,
            HttpMethod.Put,
            $"api/tasks/{taskId}/assignee",
            new { AssigneePrincipalId = memberPrincipal, Assignee = "İkinci Üye" });
        Assert.Equal(
            memberPrincipal,
            await c.ExecuteScalarAsync<int>("SELECT AssigneePrincipalId FROM Tasks WHERE Id=@taskId", new { taskId }));

        // An attachment.
        await Call(
            member,
            HttpMethod.Post,
            $"api/tasks/{taskId}/attachments",
            new { Name = "sentetik.txt", Url = "https://example.invalid/synthetic.txt", Size = "10" });
        Assert.Equal(
            memberId,
            await c.ExecuteScalarAsync<int>("SELECT UploadedBy FROM TaskAttachments WHERE TaskId=@taskId", new { taskId }));

        // The colleague is notified, the person who assigned the task is not.
        Assert.True(
            await c.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM Messages WHERE User_ID=@memberId AND Icon='task-assigned'",
                new { memberId }) > 0);
        Assert.Equal(
            0,
            await c.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM Messages WHERE User_ID=@ownerId AND Icon='task-assigned'",
                new { ownerId }));

        // Due date reminders reach the assignee.
        // Isolate the principal path from the independent product-member recipient path.
        await c.ExecuteAsync(
            "UPDATE Product_Users SET IS_DELETED=1 WHERE Product_ID=@product AND User_ID=@memberId",
            new { product, memberId });
        var recipients = (Task<IReadOnlyCollection<int>>)typeof(TaskDueDateReminderBackgroundService).Assembly.GetType(
            "TaskRite.Api.Infrastructure.Tasks.TaskDueDateReminderStore",
            true)!.GetMethod(
            "GetRecipientUserIdsAsync",
            BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(
            null,
            new object[] { c, taskId, product, CancellationToken.None })!;
        Assert.Contains(memberId, await recipients);
        await c.ExecuteAsync(
            "UPDATE Product_Users SET IS_DELETED=0 WHERE Product_ID=@product AND User_ID=@memberId",
            new { product, memberId });
        Assert.Null(await c.ExecuteScalarAsync<string?>("""
            SELECT COL_NAME(object_id,column_id)
            FROM sys.columns
            WHERE object_id=OBJECT_ID('Tasks') AND name='AssignedToUserId'
            """));

        // Permissions and a sprint.
        // Nobody changes their own permissions; the owner already holds all of them.
        await Call(
            owner,
            HttpMethod.Put,
            $"api/ProductUserManagement/{product}/users/{ownerId}/permissions",
            new { CanManageSprints = true },
            HttpStatusCode.Forbidden);
        var sprint = await Call(
            owner,
            HttpMethod.Post,
            "api/tasks/sprints",
            new
            {
                ProductId = product,
                Name = "İlk Sprint",
                StartDate = DateTime.Today,
                EndDate = DateTime.Today.AddDays(7),
                CapacityPoints = 5
            });
        var sprintId = sprint.GetProperty("id").GetInt32();
        await Call(
            owner,
            HttpMethod.Put,
            $"api/tasks/{taskId}/sprints",
            new { SprintIds = new[] { sprintId }, ExpectedSprintRevision = 0 });
        await Call(owner, HttpMethod.Post, $"api/tasks/sprints/{sprintId}/activate");
        await Call(owner, HttpMethod.Post, $"api/tasks/sprints/{sprintId}/complete", new { SendReportEmail = false });

        // A support ticket becomes a task.
        var supportDepartment = await Call(
            owner,
            HttpMethod.Post,
            $"api/products/{product}/departments",
            new { Name = "Destek Ekibi", CategoryId = catId });
        var supportDepartmentId = supportDepartment.GetProperty("department").GetProperty("id").GetInt32();
        var ticket = await Call(
            owner,
            HttpMethod.Post,
            $"api/products/{product}/tickets",
            new
            {
                Title = "Destek isteği",
                Description = "İlk ortak talepten görev",
                Priority = "medium",
                ToDepartment = supportDepartmentId
            },
            HttpStatusCode.Created);
        var ticketId = await c.ExecuteScalarAsync<int>(
            "SELECT TOP 1 ID FROM Support_Tickets WHERE Product_ID=@product ORDER BY ID DESC",
            new { product });
        await Call(
            owner,
            HttpMethod.Post,
            $"api/products/{product}/tickets/{ticketId}/convert-to-task",
            new { ProductColumnId = column, Title = "Destekten görev", AssigneePrincipalId = memberPrincipal });
        Assert.Equal(
            1,
            await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM SupportTicketTaskLinks WHERE TicketId=@ticketId", new { ticketId }));

        // Another company sees none of this.
        // A second synthetic company has no access to the first company's task/category.
        using var outsider = lab.Http();
        var other = await Call(
            outsider,
            HttpMethod.Post,
            "api/auth/register",
            new
            {
                Username = "test_outsider",
                Email = "outsider@example.invalid",
                Password = "Synthetic#Password9",
                Name = "Diğer",
                Surname = "Ekip",
                AccountName = "Sentetik Şirket B",
                WorkspaceName = ""
            });
        var verification = HttpUtility.ParseQueryString(new Uri(lab.Mail.Verification["outsider@example.invalid"]).Query)["token"]!;
        await Call(outsider, HttpMethod.Get, "api/auth/verify-email?token=" + Uri.EscapeDataString(verification));
        await Login(outsider, "test_outsider", "outsider@example.invalid");
        await Call(outsider, HttpMethod.Get, $"api/tasks/{taskId}", null, HttpStatusCode.Forbidden);
        await Call(outsider, HttpMethod.Get, $"api/products/{product}/department-categories", null, HttpStatusCode.Forbidden);
        await Call(
            outsider,
            HttpMethod.Post,
            $"api/tasks/{taskId}/attachments",
            new { Name = "denied", Url = "https://example.invalid/no", Size = "1" },
            HttpStatusCode.Forbidden);

        // A removed member loses access at once.
        await using var socket = await WireClient.ConnectAsync(lab.Address, member.DefaultRequestHeaders.Authorization!.Parameter!);
        await socket.InvokeAsync("JoinProductGroup", product);
        // Real REST mutation performs revoke commit and removes all matching live groups.
        await Call(owner, HttpMethod.Put, $"api/products/{product}/team/{memberId}");
        await Call(member, HttpMethod.Get, $"api/tasks/{taskId}", null, HttpStatusCode.Forbidden);
        var marker = Guid.NewGuid().ToString("N");
        await lab.Hub.Clients
            .Group($"product_{product}")
            .SendAsync("TaskUpdated", new { marker, ProductId = product, Title = "must not arrive" });
        await lab.Hub.Clients.Client(socket.Id).SendAsync("Barrier", new { marker });
        await socket.WaitForAsync("Barrier", marker);
        Assert.False(socket.Has("TaskUpdated", marker));
    }

    [Theory]
    [InlineData("long-create")]
    [InlineData("long-update")]
    [InlineData("unicode-loss")]
    [InlineData("registration-long-workspace")]
    [InlineData("nullable-product-status")]
    [InlineData("nullable-membership")]
    [InlineData("inactive-role")]
    [InlineData("category-scope")]
    [InlineData("missing-default-rollback")]
    [InlineData("incompatible-default-rollback")]
    [InlineData("concurrent-product-quota")]
    [InlineData("concurrent-company")]
    [InlineData("wrong-product-task")]
    [InlineData("history-failure-rollback")]
    [InlineData("fresh-nvarchar-contract")]
    [InlineData("unicode-update")]
    public async Task LegacyNegativeContract(string scenario)
    {
        await using var lab = await LegacyLab.CreateAsync();
        using var owner = lab.Http();
        await using var c = new SqlConnection(lab.Connection);
        var registration = await owner.PostAsJsonAsync(
            "api/auth/register",
            new
            {
                Username = "negative_owner",
                Email = "negative@example.invalid",
                Password = "Synthetic#Password9",
                Name = "Test",
                Surname = "Owner",
                AccountName = "Synthetic negative",
                WorkspaceName = ""
            });
        Assert.Equal(HttpStatusCode.OK, registration.StatusCode);
        var registered = await registration.Content.ReadFromJsonAsync<JsonElement>();
        var account = registered.GetProperty("accountId").GetInt32();
        var user = registered.GetProperty("userId").GetInt32();
        var token = HttpUtility.ParseQueryString(new Uri(lab.Mail.Verification["negative@example.invalid"]).Query)["token"]!;
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("api/auth/verify-email?token=" + Uri.EscapeDataString(token))).StatusCode);
        var login = await (await owner.PostAsJsonAsync(
            "api/auth/login",
            new { Username = "negative_owner", Password = "Synthetic#Password9" })).Content.ReadFromJsonAsync<JsonElement>();
        var auth = await (await owner.PostAsJsonAsync(
            "api/auth/verify-login-otp",
            new
            {
                TempToken = login.GetProperty("tempToken").GetString(),
                Code = lab.Mail.Otp["negative@example.invalid"]
            })).Content.ReadFromJsonAsync<JsonElement>();
        owner.DefaultRequestHeaders.Authorization = new("Bearer", auth.GetProperty("accessToken").GetString());
        owner.DefaultRequestHeaders.Add("X-Account-Id", account.ToString());
        async Task<HttpResponseMessage> Product(string name) => await owner.PostAsJsonAsync("api/products", new { name, status = 1 });
        var initial = await Product(new string('Ş', 50));
        Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
        var product = await c.ExecuteScalarAsync<int>("SELECT ID FROM Products WHERE AccountId=@account", new { account });
        Assert.Equal(
            new string('Ş', 50),
            await c.ExecuteScalarAsync<string>("SELECT Name FROM Products WHERE ID=@product", new { product }));
        var column = await c.ExecuteScalarAsync<int>(
            "SELECT TOP 1 Id FROM ProductColumns WHERE ProductId=@product ORDER BY Id",
            new { product });
        var principal = await c.ExecuteScalarAsync<int>("SELECT ID FROM Principals WHERE User_ID=@user", new { user });
        async Task<HttpResponseMessage> TaskCreate(int col)
            => await owner.PostAsJsonAsync(
                "api/tasks",
                new
                {
                    ProductId = product,
                    Title = "Synthetic task",
                    ProductColumnId = col,
                    Priority = "medium",
                    Assignee = "Test Owner",
                    AssigneePrincipalId = principal
                });
        async Task Expect(HttpResponseMessage r, params HttpStatusCode[] codes)
        {
            var body = await r.Content.ReadAsStringAsync();
            Assert.True(codes.Contains(r.StatusCode), $"{scenario}: {(int)r.StatusCode} {body}");
        }
        switch (scenario)
        {
            case "long-create":
                await Expect(await Product(new string('a', 51)), HttpStatusCode.BadRequest);
                Assert.Equal(1, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Products"));
                break;
            case "unicode-loss":
                await Expect(await Product("Product 😀"), HttpStatusCode.BadRequest);
                Assert.Equal(1, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Products"));
                break;
            case "long-update":
                await Expect(
                    await owner.PutAsJsonAsync(
                        $"api/products/{product}",
                        new { name = new string('a', 51), manager_user_id = user, status = 1 }),
                    HttpStatusCode.BadRequest);
                Assert.Equal(
                    new string('Ş', 50),
                    await c.ExecuteScalarAsync<string>("SELECT Name FROM Products WHERE ID=@product", new { product }));
                break;
            case "unicode-update":
                await Expect(
                    await owner.PutAsJsonAsync($"api/products/{product}", new { name = "Emoji 😀", manager_user_id = user, status = 1 }),
                    HttpStatusCode.BadRequest);
                Assert.Equal(
                    new string('Ş', 50),
                    await c.ExecuteScalarAsync<string>("SELECT Name FROM Products WHERE ID=@product", new { product }));
                break;
            case "fresh-nvarchar-contract":
                // Synthetic storage variant; never presented as the received legacy schema.
                var dependentIndexes = await c.QueryAsync<string>("""
                    SELECT DISTINCT i.name
                    FROM sys.indexes i
                    JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id
                    JOIN sys.columns x ON x.object_id=k.object_id AND x.column_id=k.column_id
                    WHERE i.object_id=OBJECT_ID('Products') AND x.name='Name' AND i.is_primary_key=0
                    AND i.is_unique_constraint=0
                    """);
                foreach (var index in dependentIndexes)
                    await c.ExecuteAsync("DROP INDEX [" + index.Replace("]", "]]") + "] ON Products");
                await c.ExecuteAsync("ALTER TABLE Products ALTER COLUMN Name nvarchar(200) COLLATE Turkish_CI_AS NOT NULL");
                var wide = new string('Ş', 150) + " 😀";
                await Expect(await Product(wide), HttpStatusCode.OK);
                Assert.Equal(wide, await c.ExecuteScalarAsync<string>("SELECT Name FROM Products WHERE ID=(SELECT MAX(ID) FROM Products)"));
                break;
            case "registration-long-workspace":
                using (var h = lab.Http())
                    await Expect(
                        await h.PostAsJsonAsync(
                            "api/auth/register",
                            new
                            {
                                Username = "long_registration",
                                Email = "long@example.invalid",
                                Password = "Synthetic#Password9",
                                Name = "Long",
                                Surname = "Test",
                                AccountName = "Long company",
                                WorkspaceName = new string('a', 51)
                            }),
                        HttpStatusCode.BadRequest);
                Assert.Equal(0, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Users WHERE Username='long_registration'"));
                Assert.Equal(1, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Accounts"));
                break;
            case "nullable-product-status":
                await c.ExecuteAsync("UPDATE Products SET Status=NULL WHERE ID=@product", new { product });
                await Expect(await owner.GetAsync("api/products"), HttpStatusCode.OK);
                // Product NULL maps to inactive (repository snapshot) and cannot authorize writes.
                await Expect(await TaskCreate(column), HttpStatusCode.Forbidden);
                Assert.Equal(0, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Tasks WHERE ProductId=@product", new { product }));
                break;
            case "nullable-membership":
            case "inactive-role":
                // Owner/manager is a separate authorized identity; test a normal synthetic member.
                await c.ExecuteAsync("UPDATE Products SET Owner_User_ID=NULL,Manager_User_ID=NULL WHERE ID=@product", new { product });
                if (scenario == "nullable-membership")
                {
                    await Assert.ThrowsAsync<SqlException>(() => c.ExecuteAsync(
                        "UPDATE Product_Users SET Status=NULL WHERE Product_ID=@product",
                        new { product }));
                    await c.ExecuteAsync(
                        "UPDATE Product_Users SET IS_DELETED=NULL WHERE Product_ID=@product AND User_ID=@user",
                        new { product, user });
                }
                else
                    await c.ExecuteAsync("UPDATE ProductRoles SET IsActive=0 WHERE Id=1");
                await Expect(
                    await owner.GetAsync($"api/products/{product}/department-categories"),
                    scenario == "inactive-role" ? HttpStatusCode.Forbidden : HttpStatusCode.OK);
                if (scenario == "inactive-role")
                    await Expect(await TaskCreate(column), HttpStatusCode.Forbidden);
                break;
            case "category-scope":
                await Expect(await Product("Second product"), HttpStatusCode.OK);
                var second = await c.ExecuteScalarAsync<int>("SELECT MAX(ID) FROM Products");
                await Expect(
                    await owner.PostAsJsonAsync($"api/products/{product}/department-categories", new { Name = "One", Code = "SAME" }),
                    HttpStatusCode.OK);
                await Expect(
                    await owner.PostAsJsonAsync($"api/products/{second}/department-categories", new { Name = "Two", Code = "SAME" }),
                    HttpStatusCode.BadRequest);
                Assert.Equal(1, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Department_Categories WHERE Code='SAME'"));
                await c.ExecuteAsync("""
                    INSERT Department_Categories(Code,Name,Product_ID,Is_System,Created_By)
                    VALUES('AMBIG',N'Ambiguous',NULL,0,@user)
                    """, new { user });
                var ambiguous = await c.ExecuteScalarAsync<int>("SELECT ID FROM Department_Categories WHERE Code='AMBIG'");
                var categories = await owner.GetStringAsync($"api/products/{product}/department-categories");
                Assert.DoesNotContain("AMBIG", categories);
                await Expect(
                    await owner.PostAsJsonAsync(
                        $"api/products/{product}/departments",
                        new { Name = "Denied category", CategoryId = ambiguous }),
                    HttpStatusCode.BadRequest);
                break;
            case "missing-default-rollback":
            case "incompatible-default-rollback":
                // Explicit fault injection in the owned fixture, not a claim about production DDL.
                var def = await c.ExecuteScalarAsync<string>("""
                    SELECT d.name
                    FROM sys.default_constraints d
                    JOIN sys.columns x ON x.default_object_id=d.object_id
                    WHERE d.parent_object_id=OBJECT_ID('Product_Users') AND x.name='Status'
                    """);
                Assert.False(string.IsNullOrEmpty(def));
                await c.ExecuteAsync("ALTER TABLE Product_Users DROP CONSTRAINT [" + def.Replace("]", "]]") + "]");
                if (scenario == "incompatible-default-rollback")
                    await c.ExecuteAsync("ALTER TABLE Product_Users ADD CONSTRAINT Test_BadDefault DEFAULT(0) FOR Status");
                var response = await Product("Fault injected product");
                await Expect(response, HttpStatusCode.OK);
                Assert.Equal(
                    1,
                    await c.ExecuteScalarAsync<int>("SELECT Status FROM Product_Users WHERE Product_ID=(SELECT MAX(ID) FROM Products)"));
                break;
            case "concurrent-product-quota":
                var requests = await Task.WhenAll(Enumerable.Range(1, 5).Select(i => Product("Concurrent " + i)));
                Assert.Equal(2, requests.Count(r => r.StatusCode == HttpStatusCode.OK));
                Assert.Equal(3, requests.Count(r => r.StatusCode == HttpStatusCode.Forbidden));
                Assert.Equal(3, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Products WHERE AccountId=@account", new { account }));
                break;
            case "concurrent-company":
                var companies = await Task.WhenAll(Enumerable.Range(1, 2)
                    .Select(i => owner.PostAsJsonAsync("api/workspace-accounts", new { Name = "Concurrent company " + i })));
                Assert.All(companies, r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
                Assert.Equal(1, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Accounts"));
                break;
            case "wrong-product-task":
                await Expect(await Product("Other product"), HttpStatusCode.OK);
                var foreignColumn = await c.ExecuteScalarAsync<int>(
                    "SELECT TOP 1 Id FROM ProductColumns WHERE ProductId<>@product",
                    new { product });
                await Expect(await TaskCreate(foreignColumn), HttpStatusCode.BadRequest);
                Assert.Equal(0, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Tasks"));
                break;
            case "history-failure-rollback":
                await c.ExecuteAsync("ALTER TABLE Task_History ADD CONSTRAINT Test_RejectHistory CHECK(Task_ID<0)");
                await Expect(await TaskCreate(column), HttpStatusCode.InternalServerError, HttpStatusCode.Conflict);
                Assert.Equal(0, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Tasks"));
                Assert.Equal(0, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Task_History"));
                break;
        }
    }
}

internal sealed class LegacyLab : IAsyncDisposable
{
    static string Master => DockerTestEnvironment.MasterConnection;
    readonly string catalog;
    readonly WebApplication app;

    LegacyLab(string name, string connection, WebApplication app, CapturedMail mail)
    {
        catalog = name;
        Connection = connection;
        this.app = app;
        Mail = mail;
    }

    public string Connection { get; }
    public CapturedMail Mail { get; }
    public Uri Address => new(app.Urls.Single());
    public IHubContext<GeneralHub> Hub => app.Services.GetRequiredService<IHubContext<GeneralHub>>();
    public IServiceScope Scope() => app.Services.CreateScope();
    public HttpClient Http() => new(new HttpClientHandler { CookieContainer = new CookieContainer() }) { BaseAddress = Address };

    public static async Task<LegacyLab> CreateAsync(bool triggerEnabled = false)
    {
        var catalog = "TaskRite_OlderSchemaFlow_" + Guid.NewGuid().ToString("N") + "_Test";
        await using var master = new SqlConnection(Master);
        await master.ExecuteAsync($"CREATE DATABASE [{catalog}] COLLATE Turkish_CI_AS");
        WebApplication? app = null;
        try
        {
            var connection = new SqlConnectionStringBuilder(Master) { InitialCatalog = catalog }.ConnectionString;
            await using (var c = new SqlConnection(connection))
            {
                await c.OpenAsync();
                await c.ExecuteAsync(
                    await File.ReadAllTextAsync(DockerTestEnvironment.FixturePath("older-schema/tables.sql")),
                    commandTimeout: 90);
                await c.ExecuteAsync(await File.ReadAllTextAsync(DockerTestEnvironment.FixturePath("older-schema/seed.sql")));
                // This table exists in installations of that age, but not in tables.sql.
                await c.ExecuteAsync("CREATE SCHEMA Messaging");
                await c.ExecuteAsync(
                    "CREATE TABLE Messaging.ProcessedMessages(MessageId uniqueidentifier NOT NULL,MessageType nvarchar(150) NOT NULL,ProcessedAtUtc datetime2(7) NOT NULL,CONSTRAINT PK_ProcessedMessages PRIMARY KEY(MessageId,MessageType));");
                await CurrentRuntimeFixture.MailAndCredentialsAsync(c);
                await CurrentRuntimeFixture.CalendarClaimsAsync(c);
                await CurrentRuntimeFixture.RemoteControlAsync(c);
                await CurrentRuntimeFixture.ExecuteAsync(c, "/work/database/migrations/0044_gitlab_permissions_and_todos.sql");
                await CurrentRuntimeFixture.RecentMigrationsAsync(c);
                if (triggerEnabled)
                    await LegacyRegressionProfile.InstallVerifiedTriggerAsync(c);
            }
            var b = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = "Testing",
                ContentRootPath = AppContext.BaseDirectory
            });
            b.Configuration.Sources.Clear();
            b.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = connection,
                ["ConnectionStrings:Dashboard"] = connection,
                ["Deployment:Mode"] = "SaaS",
                ["Jwt:SecretKey"] = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
                ["Jwt:Issuer"] = "taskrite-tests",
                ["Jwt:Audience"] = "taskrite-tests",
                ["Messaging:Provider"] = "Direct",
                ["App:FrontendBaseUrl"] = "http://localhost",
                ["Cors:AllowedOrigins:0"] = "http://localhost"
            });
            b.Configuration["Auth:LoginOtp:ActiveKeyId"] = "synthetic";
            b.Configuration["Auth:LoginOtp:Keys:synthetic"] = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(
                "Independent synthetic login OTP key; never production")));
            b.Configuration["GitLab:TokenProtection:EncryptionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            b.WebHost.UseUrls("http://127.0.0.1:0");
            b.Logging.ClearProviders();
            b.Services.AddTaskRiteAuthentication(b.Configuration);
            b.Services.AddTaskRiteCoreServices(b.Configuration, b.WebHost);
            b.Services.AddTaskRiteApplicationServices(b.Configuration);
            b.Services.AddTaskRiteLicensing(b.Configuration);
            b.Services.AddSingleton<IEntitlementService, SaasEntitlementService>();
            // No background schedulers, SMTP, broker or production host configuration.
            b.Services.RemoveAll<IHostedService>();
            b.Services.AddHostedService(sp => sp.GetRequiredService<RealtimeSingleInstanceLease>());
            var mail = new CapturedMail();
            b.Services.Replace(ServiceDescriptor.Singleton<IAuthEmailSender>(mail));
            b.Services.Replace(ServiceDescriptor.Singleton<IEmailDeliveryService>(mail));
            b.Services.Replace(ServiceDescriptor.Singleton<IForgotPasswordEmailSender>(mail));
            b.Services.AddControllers().ConfigureApplicationPartManager(m =>
            {
                m.FeatureProviders.Clear();
                m.FeatureProviders.Add(new LegacyControllers());
            });
            app = b.Build();
            app.Use(async (context, next) =>
            {
                try
                {
                    await next();
                }
                catch (Exception ex)
                {
                    context.Response.StatusCode = 500;
                    await context.Response.WriteAsJsonAsync(new { error = ex.GetType().Name, message = ex.Message });
                }
            });
            app.UseAuthentication();
            app.UseMiddleware<AccountScopeMiddleware>();
            app.UseAuthorization();
            app.MapControllers();
            app.MapHub<GeneralHub>("/generalHub");
            await app.StartAsync();
            return new(catalog, connection, app, mail);
        }
        catch
        {
            if (app != null)
                await app.DisposeAsync();
            await Drop(catalog);
            throw;
        }
    }

    static async Task Drop(string catalog)
    {
        if (!Regex.IsMatch(catalog, "^TaskRite_OlderSchemaFlow_[a-f0-9]{32}_Test$"))
            throw new InvalidOperationException("Unowned catalog");
        SqlConnection.ClearAllPools();
        await using var c = new SqlConnection(Master);
        await c.ExecuteAsync($"""
            ALTER DATABASE [{catalog}]
            SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
            DROP DATABASE [{catalog}]
            """);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
        finally
        {
            await Drop(catalog);
        }
    }

    sealed class LegacyControllers : IApplicationFeatureProvider<ControllerFeature>
    {
        public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
        {
            foreach (var t in new[]
            {
                typeof(AuthController), typeof(ForgotPasswordController), typeof(UserProfilesController),
                typeof(WorkspaceAccountsController), typeof(ProductsController), typeof(BillingController),
                typeof(DepartmentsController), typeof(TasksController), typeof(SupportTicketsController),
                typeof(MessagesController), typeof(ProductUserManagementController)
            })
                feature.Controllers.Add(t.GetTypeInfo());
        }
    }

    public sealed class CapturedMail : IAuthEmailSender, IEmailDeliveryService, IForgotPasswordEmailSender
    {
        public Dictionary<string, string> Reset { get; } = new();

        public Task SendResetCodeAsync(
            ForgotPasswordSmtpSettings? settings,
            string email,
            string display,
            string code,
            DateTime expiry,
            CancellationToken ct = default)
        {
            Reset[email] = code;
            return Task.CompletedTask;
        }

        public Dictionary<string, string> Verification { get; } = new();
        public Dictionary<string, string> Otp { get; } = new();

        public Task SendLoginOtpAsync(AuthSmtpSettings settings, string email, string display, string code, CancellationToken ct = default)
        {
            Otp[email] = code;
            return Task.CompletedTask;
        }

        public Task SendEmailVerificationAsync(
            AuthSmtpSettings settings,
            string email,
            string display,
            string url,
            CancellationToken ct = default)
        {
            Verification[email] = url;
            return Task.CompletedTask;
        }

        public Task SendWelcomeAsync(
            AuthSmtpSettings settings,
            string email,
            string display,
            string account,
            string workspace,
            bool has,
            CancellationToken ct = default)
            => Task.CompletedTask;

        public Task SendEmailAsync(string recipient, string subject, string body, bool isHtml = false, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}
