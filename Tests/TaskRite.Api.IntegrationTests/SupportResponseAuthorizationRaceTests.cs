using Dapper;
using Microsoft.Data.SqlClient;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.SupportTickets;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

// Requires the existing owned/signed SQL fixture. Never creates a DB; installs only the reply receipt table when it is missing.
public sealed class SupportResponseAuthorizationRaceTests(SqlServerIntegrationFixture fixture) : IClassFixture<SqlServerIntegrationFixture>
{
    [Theory]
    [InlineData("legacy", "membership")]
    [InlineData("keyed", "membership")]
    [InlineData("delete", "membership")]
    [InlineData("legacy", "visibility")]
    [InlineData("keyed", "visibility")]
    [InlineData("delete", "visibility")]
    [InlineData("legacy", "department")]
    [InlineData("keyed", "department")]
    [InlineData("delete", "department")]
    [InlineData("legacy", "user")]
    [InlineData("keyed", "user")]
    [InlineData("delete", "user")]
    public async Task CommittedRevocationWinsAgainstAnAdmittedMutation(string mode, string revocation)
    {
        await fixture.AssertSafeSchemaAsync();
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var setup = await fixture.OpenConnectionAsync();
        await SupportReplyReceiptSqlTests.EnsureReceiptSchemaAsync(setup);
        var department = revocation == "department" ? await setup.ExecuteScalarAsync<int>(
            """
            INSERT dbo.Departments(Product_ID,Name,Is_Deleted)
            VALUES(@product,'Synthetic reply race',0);
            SELECT CAST(SCOPE_IDENTITY() AS int)
            """,
            new { product = data.ProductAId }) : (int?)null;
        if (department.HasValue)
            await setup.ExecuteAsync("""
                INSERT dbo.Department_Users(Department_ID,User_ID,Is_Deleted)
                VALUES(@department,@actor,0)
                """, new { department, actor = data.UserBId });
        var ticket = await CreateTicket(setup, data, department);
        var response = await setup.ExecuteScalarAsync<int>(
            """
            INSERT dbo.Support_Ticket_Responses(Ticket_ID,Content,Created_By,Is_Deleted)
            VALUES(@ticket,'Seed public reply',@actor,0);
            SELECT CAST(SCOPE_IDENTITY() AS int)
            """,
            new { ticket, actor = data.UserBId });
        var repository = new SupportTicketResponseRepository(fixture.Configuration);
        try
        {
            Assert.True(await repository.CanAccessTicketAsync(data.ProductAId, ticket, data.UserBId));
            var before = await Snapshot(setup, ticket);
            await using var revoker = await fixture.OpenConnectionAsync();
            await using var tx = (SqlTransaction)await revoker.BeginTransactionAsync();
            // The real membership writer takes this gate before actor/target rows.
            if (revocation == "membership")
                Assert.True(await ProductMembershipMutationLock.TryAcquireAsync(tx, data.ProductAId, default));
            var parameters = new { product = data.ProductAId, actor = data.UserBId, ticket, department };
            var sql = revocation switch
            {
                "membership" => "UPDATE dbo.Product_Users SET IS_DELETED=1 WHERE Product_ID=@product AND User_ID=@actor",
                "visibility" => "UPDATE dbo.Support_Tickets SET Assigned_To=NULL WHERE ID=@ticket",
                "department" => "UPDATE dbo.Department_Users SET Is_Deleted=1 WHERE Department_ID=@department AND User_ID=@actor",
                _ => "UPDATE dbo.Users SET Is_Active=0 WHERE ID=@actor"
            };
            await revoker.ExecuteAsync(sql, parameters, tx);
            var pending = DeniedMutation(repository, mode, data.ProductAId, ticket, response, data.UserBId);
            // Revocation owns a required lock. A write must not complete through it.
            await Task.Delay(100);
            Assert.False(pending.IsCompleted);
            await tx.CommitAsync();
            Assert.True(await pending.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal(before, await Snapshot(setup, ticket));
            Assert.Equal(0, await setup.ExecuteScalarAsync<int>(
                "SELECT CONVERT(int,Is_Deleted) FROM dbo.Support_Ticket_Responses WHERE ID=@response", new { response }));
        }
        finally
        {
            await Cleanup(setup, ticket);
            if (department.HasValue)
                await setup.ExecuteAsync("""
                    DELETE dbo.Department_Users
                    WHERE Department_ID=@department;
                    DELETE dbo.Departments
                    WHERE ID=@department
                    """, new { department });
        }
    }

    [Fact]
    public async Task SharedAdmissionAllowsAnotherTicketToCommitAndThenRejectsRevokedReplay()
    {
        await fixture.AssertSafeSchemaAsync();
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var setup = await fixture.OpenConnectionAsync();
        await SupportReplyReceiptSqlTests.EnsureReceiptSchemaAsync(setup);
        var ticket = await CreateTicket(setup, data, null);
        var repository = new SupportTicketResponseRepository(fixture.Configuration);
        try
        {
            await using (var other = await fixture.OpenConnectionAsync())
            await using (var tx = (SqlTransaction)await other.BeginTransactionAsync())
            {
                Assert.True(await ProductMembershipMutationLock.TryAcquireSharedAsync(tx, data.ProductAId, default));
                // An exclusive product-wide reply gate would fail this independent writer.
                var created = await repository.AddResponseWithReceiptAsync(
                    data.ProductAId,
                    ticket,
                    data.UserBId,
                    "Reply",
                    new(),
                    "stable-intent")
                    .WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(TicketReplyWriteStatus.Created, created.Status);
                var replay = await repository.AddResponseWithReceiptAsync(
                    data.ProductAId,
                    ticket,
                    data.UserBId,
                    "Reply",
                    new(),
                    "stable-intent");
                Assert.Equal(TicketReplyWriteStatus.Replayed, replay.Status);
                Assert.Equal(created.ResponseId, replay.ResponseId);
                Assert.Equal(TicketReplyWriteStatus.Conflict,
                    (await repository.AddResponseWithReceiptAsync(
                        data.ProductAId,
                        ticket,
                        data.UserBId,
                        "Different",
                        new(),
                        "stable-intent")).Status);
                await tx.CommitAsync();
            }
            var before = await Snapshot(setup, ticket);
            await setup.ExecuteAsync("UPDATE dbo.Product_Users SET IS_DELETED=1 WHERE Product_ID=@product AND User_ID=@actor",
                new { product = data.ProductAId, actor = data.UserBId });
            Assert.Equal(TicketReplyWriteStatus.Forbidden,
                (await repository.AddResponseWithReceiptAsync(
                    data.ProductAId,
                    ticket,
                    data.UserBId,
                    "Reply",
                    new(),
                    "stable-intent")).Status);
            Assert.Equal(before, await Snapshot(setup, ticket));
        }
        finally
        {
            await Cleanup(setup, ticket);
        }
    }

    private static async Task<bool> DeniedMutation(
        SupportTicketResponseRepository repository,
        string mode,
        int product,
        int ticket,
        int response,
        int actor)
    {
        try
        {
            if (mode == "keyed")
                return (await repository.AddResponseWithReceiptAsync(
                    product,
                    ticket,
                    actor,
                    "Denied reply",
                    new(),
                    "revoked-intent")).Status == TicketReplyWriteStatus.Forbidden;
            if (mode == "delete")
                await repository.DeleteResponseAsync(product, ticket, response, actor, new());
            else
                await repository.AddResponseAsync(product, ticket, actor, "Denied reply", new());
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static Task<int> CreateTicket(SqlConnection connection, MobileTaskManagementFixture data, int? department)
        => connection.ExecuteScalarAsync<int>("""
            INSERT dbo.Support_Tickets(Product_ID,Title,Created_By,Assigned_To,To_Department,Status,Priority,Is_Deleted)
            VALUES(@product,'Synthetic authorization race',@owner,@assigned,@department,'open','medium',0);
            SELECT CAST(SCOPE_IDENTITY() AS int);
            """,
                new
                {
                    product = data.ProductAId,
                    owner = data.UserAId,
                    assigned = department.HasValue ? (int?)null : data.UserBId,
                    department
                });

    private sealed record MutationSnapshot(int Replies, int History, int Receipts);

    private static Task<MutationSnapshot> Snapshot(SqlConnection connection, int ticket)
        => connection.QuerySingleAsync<MutationSnapshot>("""
            SELECT (SELECT COUNT(*) FROM dbo.Support_Ticket_Responses WHERE Ticket_ID=@ticket) Replies,
              (SELECT COUNT(*) FROM dbo.Support_Ticket_History WHERE Ticket_ID=@ticket) History,
              (SELECT COUNT(*) FROM dbo.SupportTicketReplyReceipts WHERE TicketId=@ticket) Receipts
            """, new { ticket });

    private static Task Cleanup(SqlConnection connection, int ticket)
        => connection.ExecuteAsync("""
            DELETE dbo.SupportTicketReplyReceipts
            WHERE TicketId=@ticket;
            DELETE dbo.Support_Ticket_History
            WHERE Ticket_ID=@ticket;
            DELETE dbo.Support_Ticket_Responses
            WHERE Ticket_ID=@ticket;
            DELETE dbo.Support_Tickets
            WHERE ID=@ticket
            """, new { ticket });
}
