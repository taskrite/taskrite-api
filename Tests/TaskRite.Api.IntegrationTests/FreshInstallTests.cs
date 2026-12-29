using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Web;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Infrastructure.Chat;
using TaskRite.Api.Infrastructure.DeliveryControl;
using TaskRite.Api.Infrastructure.Messaging;
using TaskRite.DatabaseMigrator;
using TaskRite.TestIsolation;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

/// <summary>A database built only by the migrations, without any table added by a test, has to be usable.</summary>
[Collection("Realtime")]
public sealed class FreshInstallTests
{
    private const string Email = "owner@fresh.invalid", Password = "Synthetic#Password9";

    [Fact]
    public async Task First_user_can_register_log_in_and_use_the_portal_and_dashboard()
    {
        await using var database = await MigratedDatabase.CreateAsync("/work/database/migrations");
        await using var sql = await SqlServerIntegrationFixture.ForOwnedDocker(database.ConnectionString).OpenConnectionAsync();
        // What an administrator sets up: a mail server and a plan that includes the customer portal.
        await sql.ExecuteAsync("""
            INSERT dbo.Smtp_Settings(Host,Port,Username,Password,Enable_Ssl,From_Email,From_Name,Is_Active)
            VALUES('smtp.fresh.invalid',2525,'synthetic','not-a-credential',0,'sender@fresh.invalid','Synthetic',1);
            UPDATE dbo.PlanFeatures SET IsEnabled=1 WHERE FeatureKey=N'Customer_Ticket';
            """);

        var mail = new LegacyLab.CapturedMail();
        var settings = new Dictionary<string, string?>
        {
            ["Database:Readiness:MigrationsDirectory"] = "/work/database/migrations",
            ["App:FrontendBaseUrl"] = "http://localhost",
            ["Cors:AllowedOrigins:0"] = "http://localhost",
            ["SaaS:EnabledFeatures:0"] = "Customer_Ticket",
            ["Auth:LoginOtp:ActiveKeyId"] = "fresh-install",
            ["Auth:LoginOtp:Keys:fresh-install"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        };
        await using var host = await RuntimeHost.StartAsync(
            AcceptanceDatabase.BorrowCanonicalFixture(database.ConnectionString),
            "Direct",
            settings,
            services =>
            {
                services.Replace(ServiceDescriptor.Singleton<IAuthEmailSender>(mail));
                // The host records notifications instead of saving them; this test needs the saved row.
                services.Replace(ServiceDescriptor.Scoped<INotificationDeliveryService, NotificationDeliveryService>());
            }, environmentName: "Testing");
        var http = host.Http;
        http.DefaultRequestHeaders.TryAddWithoutValidation("Origin", "http://localhost");

        var registered = await Send(
            http,
            HttpMethod.Post,
            "api/auth/register",
            new
            {
                Username = "fresh_owner",
                Email,
                Password,
                Name = "Fresh",
                Surname = "Owner",
                AccountName = "Synthetic company",
                WorkspaceName = ""
            });
        var token = HttpUtility.ParseQueryString(new Uri(mail.Verification[Email]).Query)["token"]!;
        await Send(http, HttpMethod.Get, "api/auth/verify-email?token=" + Uri.EscapeDataString(token));
        var login = await Send(http, HttpMethod.Post, "api/auth/login", new { Username = "fresh_owner", Password });
        var session = await Send(
            http,
            HttpMethod.Post,
            "api/auth/verify-login-otp",
            new { TempToken = login.GetProperty("tempToken").GetString(), Code = mail.Otp[Email] });
        http.DefaultRequestHeaders.Authorization = new("Bearer", session.GetProperty("accessToken").GetString());
        http.DefaultRequestHeaders.Add("X-Account-Id", registered.GetProperty("accountId").GetInt32().ToString());

        await Send(http, HttpMethod.Post, "api/products", new { name = "First product", status = 1 });
        var product = await sql.ExecuteScalarAsync<int>("SELECT ID FROM dbo.Products WHERE Name=N'First product'");

        await DepartmentCategoriesWork(http, sql, product);
        await SprintsAndTaskCommitsWork(http, sql, product);

        await using (var transaction = (SqlTransaction)await sql.BeginTransactionAsync())
        {
            var optional = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DeliveryControl:FollowUps:Enabled"] = "true",
                ["Notifications:TransactionalOutbox:Enabled"] = "true"
            }).Build();
            Assert.True(await DeliveryFollowupService.AvailableAsync(optional, sql, transaction, default));
            await NotificationOutboxSchema.RequireAsync(sql, transaction, default);
        }
        Assert.True(await DurableChatCapability.IsAvailableAsync(sql));

        var owner = registered.GetProperty("userId").GetInt32();
        await host.App.Services
            .GetRequiredService<INotificationDispatcher>()
            .DispatchAsync(new() { UserIds = [owner], Title = "Synthetic notification" });
        Assert.Equal(1, await sql.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM dbo.Messages
            WHERE User_ID=@owner AND Title=N'Synthetic notification'
            """, new { owner }));

        await Send(
            http,
            HttpMethod.Post,
            $"api/products/{product}/customer-ticketing/customers",
            new { CompanyName = "Synthetic customer", ContactName = "Contact", ContactEmail = "contact@fresh.invalid" });
        Assert.Contains(
            "Synthetic customer",
            (await Send(http, HttpMethod.Get, $"api/products/{product}/customer-ticketing/desk/customers")).GetRawText());

        await Send(
            http,
            HttpMethod.Put,
            $"api/Dashboard/preferences?productId={product}",
            new { Layout = new { Version = 0, Widgets = Array.Empty<object>() } });
        Assert.Equal(
            1,
            await sql.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM dbo.User_Dashboard_Layouts WHERE Product_ID=@product",
                new { product }));
        Assert.Equal(0, await sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.SupportTicketSlaPolicies"));
        Assert.NotNull(await sql.ExecuteScalarAsync<int?>("SELECT COL_LENGTH(N'dbo.TaskAttachments', N'UploadedBy')"));
    }

    private static async Task SprintsAndTaskCommitsWork(HttpClient http, SqlConnection sql, int product)
    {
        var start = DateTime.UtcNow.Date;
        var sprint = (await Send(
            http,
            HttpMethod.Post,
            "api/tasks/sprints",
            new { ProductId = product, Name = "Sprint 1", StartDate = start, EndDate = start.AddDays(13) }))
            .GetProperty("id")
            .GetInt32();
        Task<long> Revision()
            => sql.ExecuteScalarAsync<long>("SELECT SprintRevision FROM dbo.TaskSprints WHERE Id=@sprint", new { sprint });
        await Send(
            http,
            HttpMethod.Patch,
            $"api/tasks/sprints/{sprint}/schedule",
            new
            {
                StartDate = $"{start:yyyy-MM-dd}",
                EndDate = $"{start.AddDays(6):yyyy-MM-dd}",
                ExpectedSprintRevision = await Revision()
            });
        await Send(http, HttpMethod.Post, $"api/tasks/sprints/{sprint}/activate");
        await Send(http, HttpMethod.Put, $"api/tasks/sprints/{sprint}/notes", new { ReviewNotes = "Reviewed" });
        await Send(
            http,
            HttpMethod.Post,
            $"api/tasks/sprints/{sprint}/complete",
            new
            {
                UnfinishedDisposition = "keep",
                ExpectedSprintRevision = await Revision(),
                ExpectedTaskRevisions = Array.Empty<object>(),
                IdempotencyKey = Guid.NewGuid().ToString(),
                SendReportEmail = false
            });
        Assert.Equal(1, await sql.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM dbo.TaskSprints
            WHERE Id=@sprint AND CreatedBy IS NOT NULL AND UpdatedAt IS NOT NULL
            AND UpdatedBy IS NOT NULL AND CompletedAt IS NOT NULL
            """, new { sprint }));

        var column = await sql.ExecuteScalarAsync<int>(
            "SELECT TOP(1) Id FROM dbo.ProductColumns WHERE ProductId=@product ORDER BY ColumnOrder",
            new { product });
        await Send(
            http,
            HttpMethod.Post,
            "api/tasks",
            new { ProductId = product, ProductColumnId = column, Title = "First task", Priority = "medium" });
        var task = await sql.ExecuteScalarAsync<int>("SELECT Id FROM dbo.Tasks WHERE Title=N'First task'");
        await Send(http, HttpMethod.Get, $"api/tasks/{task}/git/commits");
    }

    private static async Task DepartmentCategoriesWork(HttpClient http, SqlConnection sql, int product)
    {
        async Task<JsonElement[]> Categories(int id) =>
            (await Send(http, HttpMethod.Get, $"api/products/{id}/department-categories"))
                .GetProperty("categories")
                .EnumerateArray()
                .ToArray();

        var builtIn = await Categories(product);
        Assert.Equal(12, builtIn.Length);
        Assert.All(
            builtIn,
            category => Assert.True(category.GetProperty("id").GetInt32() > 0 && category.GetProperty("isSystem").GetBoolean()));

        var custom = (await Send(
            http,
            HttpMethod.Post,
            $"api/products/{product}/department-categories",
            new { Name = "Field team", Code = "FIELD" }))
            .GetProperty("category")
            .GetProperty("id")
            .GetInt32();
        await Send(http, HttpMethod.Post, $"api/products/{product}/departments", new { Name = "Installers", CategoryId = custom });
        await Send(http, HttpMethod.Post, $"api/products/{product}/departments", new { Name = "Office" });
        Assert.Equal(new[] { "Installers:FIELD", "Office:GENERAL" }, await sql.QueryAsync<string>(
            """
            SELECT d.Name+':'+c.Code
            FROM dbo.Departments d
            JOIN dbo.Department_Categories c ON c.ID=d.Category_ID
            WHERE d.Product_ID=@product
            ORDER BY d.Name
            """, new { product }));

        // A code belongs to one product: free for another product, refused twice in the same one or when it is built in.
        await Send(http, HttpMethod.Post, "api/products", new { name = "Second product", status = 1 });
        var second = await sql.ExecuteScalarAsync<int>("SELECT ID FROM dbo.Products WHERE Name=N'Second product'");
        Assert.DoesNotContain(await Categories(second), category => category.GetProperty("id").GetInt32() == custom);
        await Send(http, HttpMethod.Post, $"api/products/{second}/department-categories", new { Name = "Field team", Code = "FIELD" });
        foreach (var code in new[] { "FIELD", "SALES" })
        {
            using var refused = await http.PostAsJsonAsync(
                $"api/products/{product}/department-categories",
                new { Name = "Refused", Code = code });
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        // The migration leaves an existing table alone, also when a built-in category was removed from it.
        await sql.ExecuteAsync("DELETE dbo.Department_Categories WHERE Code=N'HR'");
        foreach (var batch in MigrationRunner.SplitBatches(await File.ReadAllTextAsync(
            "/work/database/migrations/0082_department_categories.sql")))
            await sql.ExecuteAsync(batch);
        Assert.Equal(13, await sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Department_Categories"));
    }

    private static async Task<JsonElement> Send(HttpClient http, HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{method} {path}: {(int)response.StatusCode} {text}");
        return string.IsNullOrWhiteSpace(text) ? default : JsonSerializer.Deserialize<JsonElement>(text);
    }
}
