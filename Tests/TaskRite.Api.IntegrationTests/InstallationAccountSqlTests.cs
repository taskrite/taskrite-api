using Dapper;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Billing;
using TaskRite.Api.Infrastructure.Calls;
using TaskRite.Api.Infrastructure.Departments;
using TaskRite.Api.Infrastructure.Products;
using TaskRite.Api.Infrastructure.SupportOperations;
using TaskRite.Api.Infrastructure.SupportTickets;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

/// <summary>Product A stands for a product of an existing Enterprise database: it has no account.</summary>
public sealed class InstallationAccountSqlTests(SqlServerIntegrationFixture fixture) : IClassFixture<SqlServerIntegrationFixture>
{
    [Fact]
    public async Task Startup_gives_enterprise_products_one_account_and_leaves_saas_alone()
    {
        await using var data = await TenantIsolationSqlFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        try
        {
            var ownedAccount = await AccountOfAsync(sql, data.ProductBId);
            await RemoveAccountAsync(sql, data.ProductAId);

            await StartAsync("SaaS");
            Assert.Null(await AccountOfAsync(sql, data.ProductAId));

            await StartAsync("Enterprise");
            var installation = await AccountOfAsync(sql, data.ProductAId);
            Assert.True(installation > 0);
            Assert.Equal(ownedAccount, await AccountOfAsync(sql, data.ProductBId));

            await RemoveAccountAsync(sql, data.ProductAId);
            await StartAsync("Enterprise");
            Assert.Equal(installation, await AccountOfAsync(sql, data.ProductAId));
            Assert.Equal(1, await sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Accounts WHERE DeploymentType='Installation'"));
            Assert.Equal(
                0,
                await sql.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM dbo.Subscriptions WHERE AccountId=@installation",
                    new { installation }));
        }
        finally
        {
            await CleanUpAsync(sql, data);
        }
    }

    [Fact]
    public async Task A_new_enterprise_product_belongs_to_the_installation_account()
    {
        await using var data = await TenantIsolationSqlFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var products = new ProductRepository(For("Enterprise"), NullLogger<ProductRepository>.Instance);
        var created = new List<int>();
        try
        {
            foreach (var name in new[] { "Installation one", "Installation two" })
                created.Add((await products.CreateProductAsync(new() { name = name, status = 1 }, data.ManagerAUserId)).product.id);

            var accounts = await sql.QueryAsync<int?>("SELECT AccountId FROM dbo.Products WHERE ID IN @created", new { created });
            Assert.True(Assert.Single(accounts.Distinct()) > 0);
        }
        finally
        {
            await sql.ExecuteAsync("""
                DELETE dbo.ProductColumns WHERE ProductId IN @created;
                DELETE dbo.Product_Users WHERE Product_ID IN @created;
                DELETE dbo.Products WHERE ID IN @created;
                """, new { created });
            await CleanUpAsync(sql, data);
        }
    }

    [Fact]
    public async Task Members_reach_calls_and_summaries_through_the_installation_account_but_not_through_a_company_account()
    {
        await using var data = await TenantIsolationSqlFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var calls = new CallAccess(
            fixture.Configuration,
            new WorkItemAccessService(fixture.Configuration, new ProductAccessService(fixture.Configuration)));
        Task ValidateAsync(int userId, int accountId) => calls.ValidateWorkspaceAsync(data.ProductAId, accountId, userId, default);
        try
        {
            var company = (await AccountOfAsync(sql, data.ProductAId))!.Value;
            await Assert.ThrowsAsync<HubException>(() => ValidateAsync(data.MemberAUserId, company));
            Assert.False(await IsSupportMemberAsync(sql, data.ProductAId, data.MemberAUserId));
            Assert.False(await SummarizeAsync(data.MemberAUserId, company, data.ProductAId));

            await RemoveAccountAsync(sql, data.ProductAId);
            await StartAsync("Enterprise");
            var installation = (await AccountOfAsync(sql, data.ProductAId))!.Value;

            await ValidateAsync(data.MemberAUserId, installation);
            Assert.Equal(
                2,
                (await calls.ReadAsync(data.GroupAId, data.ProductAId, installation, data.MemberAUserId, default)).Members.Length);
            Assert.True(await IsSupportMemberAsync(sql, data.ProductAId, data.MemberAUserId));
            Assert.True(await SummarizeAsync(data.MemberAUserId, installation, data.ProductAId));

            await Assert.ThrowsAsync<HubException>(() => ValidateAsync(data.MemberAUserId, company));
            await Assert.ThrowsAsync<HubException>(() => ValidateAsync(data.OutsiderBUserId, installation));
            Assert.False(await IsSupportMemberAsync(sql, data.ProductAId, data.OutsiderBUserId));
        }
        finally
        {
            await CleanUpAsync(sql, data);
        }
    }

    [Fact]
    public async Task Tickets_and_replies_with_a_key_are_stored_once_in_enterprise()
    {
        await using var data = await TenantIsolationSqlFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        await EnsureCreateReceiptSchemaAsync(sql);
        await SupportReplyReceiptSqlTests.EnsureReceiptSchemaAsync(sql);
        var tickets = new SupportTicketCreateRepository(fixture.Configuration);
        var replies = new SupportTicketResponseRepository(fixture.Configuration, new NoNotifications());
        var department = await new DepartmentRepository(fixture.Configuration).CreateAsync(
            data.ProductAId,
            data.ManagerAUserId,
            new() { Name = "Synthetic support" });
        var request = new CreateSupportTicketRequest
        {
            Title = "Synthetic ticket",
            ToDepartment = department,
            IdempotencyKey = "create-once"
        };
        Task<SupportTicketCreateWrite> CreateAsync()
            => tickets.CreateWithReceiptAsync(data.ProductAId, data.MemberAUserId, request, department, new());
        try
        {
            await RemoveAccountAsync(sql, data.ProductAId);
            await StartAsync("Enterprise");

            var created = await CreateAsync();
            var repeated = await CreateAsync();
            Assert.Equal((created.TicketId, true, false), (repeated.TicketId, repeated.Replayed, repeated.Conflict));

            Task<TicketReplyWrite> ReplyAsync()
                => replies.AddResponseWithReceiptAsync(
                    data.ProductAId,
                    created.TicketId,
                    data.MemberAUserId,
                    "Synthetic reply",
                    new(),
                    "reply-once");
            var reply = await ReplyAsync();
            Assert.Equal(TicketReplyWriteStatus.Created, reply.Status);
            var repeatedReply = await ReplyAsync();
            Assert.Equal((TicketReplyWriteStatus.Replayed, reply.ResponseId), (repeatedReply.Status, repeatedReply.ResponseId));
        }
        finally
        {
            await sql.ExecuteAsync("""
                DECLARE @tickets TABLE(Id int PRIMARY KEY);
                INSERT @tickets SELECT ID FROM dbo.Support_Tickets WHERE Product_ID=@product;
                DELETE dbo.SupportTicketReplyReceipts WHERE ProductId=@product;
                DELETE dbo.SupportTicketCreateReceipts WHERE ProductId=@product;
                DELETE dbo.Support_Ticket_History WHERE Ticket_ID IN (SELECT Id FROM @tickets);
                DELETE dbo.Support_Ticket_Responses WHERE Ticket_ID IN (SELECT Id FROM @tickets);
                DELETE dbo.Support_Tickets WHERE ID IN (SELECT Id FROM @tickets);
                """, new { product = data.ProductAId });
            await CleanUpAsync(sql, data);
        }
    }

    private IConfiguration For(string deploymentMode) => new ConfigurationBuilder()
        .AddConfiguration(fixture.Configuration)
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Deployment:Mode"] = deploymentMode })
        .Build();

    /// <summary>Runs the startup step once, as the host does.</summary>
    private async Task StartAsync(string deploymentMode)
    {
        using var adoption = new InstallationAccountAdoption(
            For(deploymentMode),
            NullLogger<InstallationAccountAdoption>.Instance,
            TimeProvider.System);
        await adoption.StartAsync(default);
        await adoption.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static Task<int?> AccountOfAsync(SqlConnection sql, int productId)
        => sql.ExecuteScalarAsync<int?>("SELECT AccountId FROM dbo.Products WHERE ID=@productId", new { productId });

    private static Task RemoveAccountAsync(SqlConnection sql, int productId)
        => sql.ExecuteAsync("UPDATE dbo.Products SET AccountId=NULL WHERE ID=@productId", new { productId });

    private static Task<bool> IsSupportMemberAsync(SqlConnection sql, int productId, int userId)
        => sql.ExecuteScalarAsync<bool>("SELECT CAST(CASE WHEN " + SupportOperationsAuthorization.Member + " THEN 1 ELSE 0 END AS bit)",
            new { ProductId = productId, UserId = userId });

    private async Task<bool> SummarizeAsync(int userId, int accountId, int productId)
    {
        var result = await new ProductCardSummaryService(
            fixture.Configuration,
            new SignedIn(userId)).ReadAsync(new(accountId, [productId]), default);
        return result.Succeeded && result.Value!.Items.Single().ProductId == productId;
    }

    private static async Task EnsureCreateReceiptSchemaAsync(SqlConnection sql)
    {
        if (await sql.ExecuteScalarAsync<int?>("SELECT OBJECT_ID(N'dbo.SupportTicketCreateReceipts', N'U')") is not null)
            return;
        using var source = typeof(InstallationAccountSqlTests).Assembly.GetManifestResourceStream("SupportCreateReceipts.sql")!;
        using var reader = new StreamReader(source);
        await using var transaction = await sql.BeginTransactionAsync();
        await sql.ExecuteAsync(await reader.ReadToEndAsync(), transaction: transaction);
        await transaction.CommitAsync();
    }

    // The installation account is owned by a user of this test, so it has to go before that user does.
    private static Task CleanUpAsync(SqlConnection sql, TenantIsolationSqlFixture data)
        => sql.ExecuteAsync("""
            UPDATE p SET AccountId=NULL FROM dbo.Products p JOIN dbo.Accounts a ON a.Id=p.AccountId WHERE a.DeploymentType='Installation';
            DELETE dbo.Accounts WHERE DeploymentType='Installation';
            DELETE dbo.Departments WHERE Product_ID=@product;
            """, new { product = data.ProductAId });

    private sealed class SignedIn(int userId) : ICurrentUserService
    {
        public int UserId => userId;
        public bool IsAuthenticated => true;
    }

    private sealed class NoNotifications : INotificationDispatcher
    {
        public Task DispatchAsync(CreateNotificationMessage message, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
