using Dapper;
using Microsoft.Data.SqlClient;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.SupportTickets;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public sealed class SupportReplyReceiptSqlTests(SqlServerIntegrationFixture fixture) : IClassFixture<SqlServerIntegrationFixture>
{
    // Every class that needs the table installs it itself, so the class order does not matter.
    internal static async Task EnsureReceiptSchemaAsync(SqlConnection connection)
    {
        if (await connection.ExecuteScalarAsync<int?>("SELECT OBJECT_ID(N'dbo.SupportTicketReplyReceipts', N'U')") is not null)
            return;
        using var source = typeof(SupportReplyReceiptSqlTests).Assembly.GetManifestResourceStream("SupportReplyReceiptDraft.sql")!;
        using var reader = new StreamReader(source);
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync(await reader.ReadToEndAsync(), transaction: transaction);
        await transaction.CommitAsync();
    }

    [Fact]
    public async Task IndependentRepositoriesRaceReplayAndRollbackWithOneNotificationPerCommit()
    {
        await fixture.AssertSafeSchemaAsync();
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var connection = await fixture.OpenConnectionAsync();
        await EnsureReceiptSchemaAsync(connection);

        var scope = new { Product = data.ProductAId, Owner = data.UserAId, Actor = data.UserBId };
        var ticket = await connection.ExecuteScalarAsync<int>("""
            INSERT dbo.Support_Tickets(Product_ID, Title, Created_By, Assigned_To, Status, Priority, Is_Deleted)
            VALUES(@Product, 'Synthetic receipt ticket', @Owner, @Actor, 'open', 'medium', 0);
            SELECT CAST(SCOPE_IDENTITY() AS int);
            """, scope);
        var sink = new NotificationCounter();
        var actor = new TicketActorContext();
        var first = new SupportTicketResponseRepository(fixture.Configuration, sink);
        var second = new SupportTicketResponseRepository(fixture.Configuration, sink);
        Task<TicketReplyWrite> Write(SupportTicketResponseRepository repo, string key, string content = "Reply")
            => repo.AddResponseWithReceiptAsync(scope.Product, ticket, scope.Actor, content, actor, key);

        try
        {
            var writes = await Task.WhenAll(Write(first, "race"), Write(second, "race"));
            var created = Assert.Single(writes, result => result.Status == TicketReplyWriteStatus.Created);
            Assert.Equal(created.ResponseId, Assert.Single(writes, result => result.Status == TicketReplyWriteStatus.Replayed).ResponseId);
            Assert.Equal(
                created.ResponseId,
                (await Write(new SupportTicketResponseRepository(fixture.Configuration, sink), "race")).ResponseId);
            Assert.Equal(TicketReplyWriteStatus.Conflict, (await Write(second, "race", "Different payload")).Status);
            Assert.Equal(1, sink.Count);
            var duplicate = await Assert.ThrowsAsync<SqlException>(() => connection.ExecuteAsync("""
                INSERT dbo.SupportTicketReplyReceipts(AccountId,ProductId,TicketId,ActorUserId,KeyHash,PayloadHash,ResponseId,CreatedAt)
                SELECT AccountId,ProductId,TicketId,ActorUserId,KeyHash,PayloadHash,ResponseId,CreatedAt
                FROM dbo.SupportTicketReplyReceipts WHERE TicketId=@ticket
                """, new { ticket }));
            Assert.Contains(duplicate.Number, new[] { 2601, 2627 });

            var constraint = "Q2ReceiptRollback_" + Guid.NewGuid().ToString("N");
            await connection.ExecuteAsync(
                $"ALTER TABLE dbo.SupportTicketReplyReceipts WITH NOCHECK ADD CONSTRAINT [{constraint}] CHECK (TicketId <> {ticket})");
            try
            {
                await Assert.ThrowsAsync<SqlException>(() => Write(first, "rollback"));
                Assert.Equal(
                    1,
                    await connection.ExecuteScalarAsync<int>(
                        "SELECT COUNT(*) FROM dbo.Support_Ticket_Responses WHERE Ticket_ID=@ticket",
                        new { ticket }));
                Assert.Equal(1, sink.Count);
            }
            finally
            {
                await connection.ExecuteAsync($"ALTER TABLE dbo.SupportTicketReplyReceipts DROP CONSTRAINT [{constraint}]");
            }
            Assert.Equal(TicketReplyWriteStatus.Created, (await Write(second, "rollback")).Status);
            Assert.Equal(2, sink.Count);

            await connection.ExecuteAsync("UPDATE dbo.Product_Users SET IS_DELETED=1 WHERE Product_ID=@Product AND User_ID=@Actor", scope);
            Assert.Equal(TicketReplyWriteStatus.Forbidden, (await Write(first, "race")).Status);
            Assert.Equal(
                2,
                await connection.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM dbo.SupportTicketReplyReceipts WHERE TicketId=@ticket",
                    new { ticket }));
            Assert.Equal(2, sink.Count);
        }
        finally
        {
            await connection.ExecuteAsync("""
                DELETE dbo.SupportTicketReplyReceipts WHERE TicketId=@ticket;
                DELETE dbo.Support_Ticket_History WHERE Ticket_ID=@ticket;
                DELETE dbo.Support_Ticket_Responses WHERE Ticket_ID=@ticket;
                DELETE dbo.Support_Tickets WHERE ID=@ticket;
                """, new { ticket });
        }
    }

    private sealed class NotificationCounter : INotificationDispatcher
    {
        private int count;
        public int Count => Volatile.Read(ref count);

        public Task DispatchAsync(CreateNotificationMessage message, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref count);
            return Task.CompletedTask;
        }
    }
}
