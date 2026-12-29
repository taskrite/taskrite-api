using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Infrastructure.SupportTickets;

/// <summary>Identifies one reply attempt. Only hashes of the key and the content are stored.</summary>
internal sealed record ReplyReceipt(int AccountId, int ProductId, int TicketId, int UserId, string KeyHash, string PayloadHash)
{
    public static ReplyReceipt For(int accountId, int productId, int ticketId, int userId, string idempotencyKey, string content) => new(
        accountId, productId, ticketId, userId,
        SupportTicketWritePolicy.Hash(idempotencyKey),
        SupportTicketWritePolicy.Hash("public-reply:" + content));
}

/// <summary>Receipts that make a reply with an Idempotency-Key safe to repeat. Callers hold the ticket lock.</summary>
internal static class SupportTicketReplyReceiptStore
{
    public static Task<bool> SchemaExistsAsync(DbConnection connection, DbTransaction? transaction, CancellationToken cancellationToken)
        => connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.SupportTicketReplyReceipts', N'U') IS NULL THEN 0 ELSE 1 END AS bit)",
            transaction: transaction,
            cancellationToken: cancellationToken));

    /// <returns>
    /// Null when the key is new; Conflict when it was used for other content; NotFound when the first reply was
    /// deleted since; otherwise the first reply.
    /// </returns>
    public static async Task<TicketReplyWrite?> FindEarlierWriteAsync(DbConnection connection, DbTransaction transaction, ReplyReceipt receipt, CancellationToken cancellationToken)
    {
        var stored = await connection.QuerySingleOrDefaultAsync<StoredReceipt>(new CommandDefinition(@"
            SELECT ResponseId, PayloadHash FROM dbo.SupportTicketReplyReceipts
            WHERE AccountId=@accountId AND ProductId=@productId AND TicketId=@ticketId AND ActorUserId=@userId AND KeyHash=@keyHash",
            new
            {
                accountId = receipt.AccountId,
                productId = receipt.ProductId,
                ticketId = receipt.TicketId,
                userId = receipt.UserId,
                keyHash = receipt.KeyHash
            },
            transaction,
            cancellationToken: cancellationToken));
        if (stored is null)
            return null;
        if (!string.Equals(stored.PayloadHash, receipt.PayloadHash, StringComparison.Ordinal))
            return new(TicketReplyWriteStatus.Conflict);

        var visibleResponse = await connection.ExecuteScalarAsync<int?>(new CommandDefinition(@"
            SELECT ID FROM dbo.Support_Ticket_Responses
            WHERE ID=@ResponseId AND Ticket_ID=@ticketId AND Created_By=@userId AND Is_Deleted=0
              AND CHARINDEX('[[INTERNAL_NOTE]]',ISNULL(Content,'') COLLATE Latin1_General_100_CI_AS)=0",
            new { stored.ResponseId, ticketId = receipt.TicketId, userId = receipt.UserId },
            transaction,
            cancellationToken: cancellationToken));
        return visibleResponse.HasValue
            ? new(TicketReplyWriteStatus.Replayed, visibleResponse.Value)
            : new(TicketReplyWriteStatus.NotFound);
    }

    public static Task SaveAsync(DbConnection connection, DbTransaction transaction, ReplyReceipt receipt, int responseId, CancellationToken cancellationToken)
        => connection.ExecuteAsync(new CommandDefinition(@"
            INSERT INTO dbo.SupportTicketReplyReceipts(AccountId,ProductId,TicketId,ActorUserId,KeyHash,PayloadHash,ResponseId,CreatedAt)
            VALUES(@accountId,@productId,@ticketId,@userId,@keyHash,@payloadHash,@responseId,SYSUTCDATETIME())",
            new
            {
                accountId = receipt.AccountId,
                productId = receipt.ProductId,
                ticketId = receipt.TicketId,
                userId = receipt.UserId,
                keyHash = receipt.KeyHash,
                payloadHash = receipt.PayloadHash,
                responseId
            },
            transaction,
            cancellationToken: cancellationToken));

    private sealed record StoredReceipt(int ResponseId, string PayloadHash);
}
