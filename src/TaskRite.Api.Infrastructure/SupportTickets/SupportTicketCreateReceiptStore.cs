using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.SupportTickets;

/// <summary>Identifies one ticket creation attempt. Only hashes of the key and the content are stored.</summary>
internal sealed record CreateReceipt(int AccountId, int ProductId, int UserId, string KeyHash, string PayloadHash);

/// <summary>Receipts that make a ticket creation with an Idempotency-Key safe to repeat.</summary>
internal static class SupportTicketCreateReceiptStore
{
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Serializes requests with the same key until the transaction ends.</summary>
    /// <exception cref="SupportTicketReceiptUnavailableException">The receipt table is not deployed yet.</exception>
    /// <exception cref="SupportTicketConcurrencyException">Another request with this key is still running.</exception>
    public static async Task<CreateReceipt> LockAsync(
        DbConnection connection,
        DbTransaction transaction,
        int productId,
        int userId,
        string idempotencyKey,
        CreateSupportTicketRequest request,
        CancellationToken cancellationToken)
    {
        var schemaExists = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT CAST(CASE WHEN OBJECT_ID('dbo.SupportTicketCreateReceipts','U') IS NULL THEN 0 ELSE 1 END AS bit)",
            transaction: transaction,
            cancellationToken: cancellationToken));
        if (!schemaExists)
            throw new SupportTicketReceiptUnavailableException();

        var accountId = await connection.QuerySingleAsync<int>(new CommandDefinition(
            "SELECT AccountId FROM dbo.Products WHERE ID=@productId",
            new { productId },
            transaction,
            cancellationToken: cancellationToken));
        var keyHash = SupportTicketWritePolicy.Hash(idempotencyKey);
        var resource = "support-create:" + SupportTicketWritePolicy.Hash($"{accountId}:{productId}:{userId}:{keyHash}");
        if (!await transaction.LockAsync(resource, LockTimeout, cancellationToken))
            throw new SupportTicketConcurrencyException();

        return new CreateReceipt(accountId, productId, userId, keyHash, SupportTicketWritePolicy.PayloadHash(request));
    }

    /// <returns>Null when the key is new; otherwise the first ticket, as a conflict when the content differs or that ticket is gone.</returns>
    public static async Task<SupportTicketCreateWrite?> FindEarlierWriteAsync(DbConnection connection, DbTransaction transaction, CreateReceipt receipt, CancellationToken cancellationToken)
    {
        var stored = await connection.QuerySingleOrDefaultAsync<StoredReceipt>(new CommandDefinition(@"
            SELECT TicketId,PayloadHash FROM dbo.SupportTicketCreateReceipts
            WHERE AccountId=@accountId AND ProductId=@productId AND ActorUserId=@userId AND KeyHash=@keyHash",
            new
            {
                accountId = receipt.AccountId,
                productId = receipt.ProductId,
                userId = receipt.UserId,
                keyHash = receipt.KeyHash
            },
            transaction,
            cancellationToken: cancellationToken));
        if (stored == null)
            return null;

        var available = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1) FROM dbo.Support_Tickets_Interactive
            WHERE ID=@TicketId AND Product_ID=@productId AND Created_By=@userId AND Is_Deleted=0",
            new { stored.TicketId, productId = receipt.ProductId, userId = receipt.UserId },
            transaction,
            cancellationToken: cancellationToken));
        return new SupportTicketCreateWrite(
            stored.TicketId,
            Replayed: true,
            Conflict: stored.PayloadHash != receipt.PayloadHash || available != 1);
    }

    public static Task SaveAsync(DbConnection connection, DbTransaction transaction, CreateReceipt receipt, int ticketId, CancellationToken cancellationToken)
        => connection.ExecuteAsync(new CommandDefinition($@"
            INSERT INTO dbo.SupportTicketCreateReceipts(AccountId,ProductId,ActorUserId,KeyHash,PayloadHash,TicketId,CreatedAt,ReplayUntil)
            VALUES(@accountId,@productId,@userId,@keyHash,@payloadHash,@ticketId,SYSUTCDATETIME(),{connection.Dialect().DateAdd("hour", "72", "SYSUTCDATETIME()")})",
            new
            {
                accountId = receipt.AccountId,
                productId = receipt.ProductId,
                userId = receipt.UserId,
                keyHash = receipt.KeyHash,
                payloadHash = receipt.PayloadHash,
                ticketId
            },
            transaction,
            cancellationToken: cancellationToken));

    private sealed class StoredReceipt
    {
        public int TicketId { get; set; }
        public string PayloadHash { get; set; } = "";
    }
}
