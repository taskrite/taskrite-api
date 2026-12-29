using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Infrastructure.Messages;
using TaskRite.Api.Infrastructure.SupportOperations;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

/// <summary>Runs the ticket visibility SQL that is only used while SupportOperations is enabled.</summary>
public sealed class SupportOperationsSqlTests(SqlServerIntegrationFixture fixture) : IClassFixture<SqlServerIntegrationFixture>
{
    [Fact]
    public async Task Ticket_visibility_and_notifications_follow_the_people_on_the_ticket()
    {
        await fixture.AssertSafeSchemaAsync();
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var connection = await fixture.OpenConnectionAsync();
        var ticket = await connection.ExecuteScalarAsync<int>("""
            INSERT dbo.Support_Tickets(Product_ID, Title, Created_By, Status, Priority, Is_Deleted)
            VALUES(@Product, 'Synthetic visibility ticket', @Author, 'open', 'medium', 0);
            SELECT CAST(SCOPE_IDENTITY() AS int);
            """, new { Product = data.ProductAId, Author = data.UserAId });
        Task<bool> CanRead(int userId) =>
            SupportOperationsAuthorization.CanRead(connection, null, data.ProductAId, ticket, userId, CancellationToken.None);

        try
        {
            Assert.True(await CanRead(data.UserAId));
            Assert.False(await CanRead(data.UserBId));

            await connection.ExecuteAsync(
                "UPDATE dbo.Support_Tickets SET Assigned_To=@Assignee WHERE ID=@ticket",
                new { Assignee = data.UserBId, ticket });
            Assert.False(await CanRead(data.UserBId));

            await connection.ExecuteAsync("""
                INSERT dbo.AccountUsers(AccountId, UserId, Role)
                SELECT AccountId, @User, 'member' FROM dbo.Products WHERE ID=@Product;
                """, new { User = data.UserBId, Product = data.ProductAId });
            Assert.True(await CanRead(data.UserBId));

            await using (var transaction = (SqlTransaction)await connection.BeginTransactionAsync())
            {
                await SupportOperationNotifications.Append(
                    connection,
                    transaction,
                    ticket,
                    "TicketAssigned",
                    "visibility-test",
                    data.UserAId,
                    CancellationToken.None);
                Assert.Equal(1, await connection.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM dbo.NotificationOutboxV1 WHERE ProductId=@Product AND AggregateId=@ticket",
                    new { Product = data.ProductAId, ticket }, transaction));
                await transaction.RollbackAsync();
            }

            var enabled = new ConfigurationBuilder()
                .AddConfiguration(fixture.Configuration)
                .AddInMemoryCollection(new Dictionary<string, string?> { ["SupportOperations:Enabled"] = "true" })
                .Build();
            Assert.True(await new MessageRepository(enabled).GetUnreadCountAsync(data.UserAId) >= 0);
        }
        finally
        {
            await connection.ExecuteAsync("DELETE dbo.Support_Tickets WHERE ID=@ticket", new { ticket });
        }
    }
}
