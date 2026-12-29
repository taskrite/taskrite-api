using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.CustomerTicketing.Attachments;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.CustomerTicketing;

public sealed class CustomerTicketAttachmentRepository : ICustomerTicketAttachmentRepository
{
    private readonly TaskRiteDatabase _database;

    public CustomerTicketAttachmentRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT CASE WHEN OBJECT_ID('dbo.CustomerTicketAttachments', 'U') IS NULL THEN 0 ELSE 1 END",
            cancellationToken: cancellationToken)) == 1;
    }

    public async Task<int?> GetProductActorUserIdAsync(int productId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var dialect = connection.Dialect();
        return await connection.ExecuteScalarAsync<int?>(new CommandDefinition($@"
            SELECT {dialect.Top("1")} u.ID
            FROM dbo.Products p
            INNER JOIN dbo.Users u ON u.ID IN (p.Owner_User_ID, p.Manager_User_ID)
            WHERE p.ID = @ProductId AND p.Deleted_At IS NULL
            ORDER BY CASE WHEN u.ID = p.Owner_User_ID THEN 1 ELSE 2 END{dialect.Limit("1")}",
            new { ProductId = productId }, cancellationToken: cancellationToken));
    }

    public async Task<int> InsertAsync(CustomerTicketAttachmentDto attachment, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            INSERT INTO dbo.CustomerTicketAttachments
                (PublicKey, ProductId, CustomerId, TicketId, MessageId, CdnFileId, UploadedByType, UploadedByUserId,
                 IsInternal, OriginalName, MimeType, FileSize, CreatedAt, IsDeleted)
            VALUES
                (@Key, @ProductId, @CustomerId, @TicketId, NULL, @CdnFileId, @UploadedByType, @UploadedByUserId,
                 0, @Name, @MimeType, @Size, SYSUTCDATETIME(), 0){connection.Dialect().ReturnIdentity()}",
            new
            {
                attachment.Key,
                attachment.ProductId,
                attachment.CustomerId,
                attachment.TicketId,
                attachment.CdnFileId,
                attachment.UploadedByType,
                attachment.UploadedByUserId,
                attachment.Name,
                attachment.MimeType,
                attachment.Size
            },
            cancellationToken: cancellationToken));
    }

    public async Task<CustomerTicketAttachmentDto?> GetByKeyAsync(string key, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<CustomerTicketAttachmentDto>(new CommandDefinition(
            CustomerTicketAttachmentSql.Projection + " WHERE a.PublicKey = @Key AND a.IsDeleted = 0",
            new { Key = key }, cancellationToken: cancellationToken));
    }

    public async Task<int> CountPendingAsync(int productId, int customerId, string uploadedByType, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            SELECT COUNT(1) FROM dbo.CustomerTicketAttachments
            WHERE ProductId = @ProductId AND CustomerId = @CustomerId AND UploadedByType = @UploadedByType
              AND MessageId IS NULL AND IsDeleted = 0
              AND CreatedAt >= {connection.Dialect().DateAdd("hour", "-24", "SYSUTCDATETIME()")}",
            new { ProductId = productId, CustomerId = customerId, UploadedByType = uploadedByType },
            cancellationToken: cancellationToken));
    }

    public async Task<int> CountLinkableAsync(IReadOnlyCollection<string> keys, AttachmentLinkScope scope, CancellationToken cancellationToken = default)
    {
        if (keys.Count == 0)
            return 0;
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1) FROM dbo.CustomerTicketAttachments
            WHERE PublicKey IN @Keys
              AND ProductId = @ProductId
              AND CustomerId = @CustomerId
              AND UploadedByType = @UploadedByType
              AND (@UploadedByUserId IS NULL OR UploadedByUserId = @UploadedByUserId)
              AND MessageId IS NULL
              AND IsDeleted = 0
              AND (TicketId IS NULL OR TicketId = @TicketId)",
            new
            {
                Keys = keys.ToArray(),
                scope.ProductId,
                scope.CustomerId,
                scope.UploadedByType,
                scope.UploadedByUserId,
                scope.TicketId
            },
            cancellationToken: cancellationToken));
    }

    public async Task SoftDeleteAsync(int attachmentId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.ExecuteAsync(new CommandDefinition(@"
            UPDATE dbo.CustomerTicketAttachments SET IsDeleted = 1, DeletedAt = SYSUTCDATETIME()
            WHERE Id = @Id AND IsDeleted = 0",
            new { Id = attachmentId }, cancellationToken: cancellationToken));
    }
}
