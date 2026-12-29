using System.Data;
using System.Data.Common;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.CustomerTicketing;
using TaskRite.Api.Application.CustomerTicketing.Models;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.CustomerTicketing;

public sealed class CustomerTicketPortalRepository : ICustomerTicketPortalRepository
{
    /// <summary>Most recent tickets returned by a portal session read.</summary>
    public const int PortalSessionTicketLimit = 200;
    /// <summary>Latest public messages per ticket in the session read; the full conversation loads when a ticket is opened.</summary>
    public const int PortalSessionMessageWindow = 30;

    private readonly TaskRiteDatabase _database;

    public CustomerTicketPortalRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<CustomerTicketCustomerDto?> GetPortalCustomerAsync(string accessKeyHash, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        return await FindCustomerAsync(connection, accessKeyHash, transaction: null, cancellationToken);
    }

    // A read-only snapshot; Serializable range locks are kept for the portal writes only.
    public async Task<CustomerTicketsResponseDto?> GetPortalSessionAsync(string accessKeyHash, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var customer = await FindCustomerAsync(connection, accessKeyHash, transaction, cancellationToken);
        if (customer == null)
            return null;

        var tickets = (await connection.QueryAsync<CustomerTicketDetailDto>(new CommandDefinition(
            CustomerTicketingSql.NewestFirst(CustomerTicketingSql.PortalTicketProjection + " AND t.CustomerId = @CustomerId")
                + " OFFSET 0 ROWS FETCH NEXT @Limit ROWS ONLY",
            new { ProductId = customer.ProductId, CustomerId = customer.Id, Limit = PortalSessionTicketLimit },
            transaction: transaction, cancellationToken: cancellationToken))).ToList();

        await LoadRecentMessagesAsync(connection, customer, tickets, transaction, cancellationToken);
        await CustomerTicketReferenceStore.PopulateReferencesAsync(connection, customer.ProductId, tickets, x => x.Id, (x, reference) => x.Reference = reference, transaction, cancellationToken);
        await AttachPortalFilesAsync(connection, tickets, transaction, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new CustomerTicketsResponseDto
        {
            customer = customer,
            tickets = tickets
        };
    }

    public async Task<CustomerTicketDetailDto?> GetPortalTicketAsync(string accessKeyHash, int ticketId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var customer = await FindCustomerAsync(connection, accessKeyHash, transaction, cancellationToken);
        if (customer == null)
            return null;
        var ticket = await LoadTicketAsync(connection, transaction, customer, ticketId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ticket;
    }

    public async Task<int?> FindPortalTicketIdByCodeAsync(string accessKeyHash, string code, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int?>(new CommandDefinition(@"
            SELECT t.Id
            FROM dbo.CustomerTickets t
            INNER JOIN dbo.CustomerTicketCustomers c ON c.Id = t.CustomerId AND c.ProductId = t.ProductId
            WHERE c.AccessKeyHash = @AccessKeyHash
              AND c.IsActive = 1
              AND c.IsDeleted = 0
              AND t.PublicCode = @Code
              AND t.IsDeleted = 0",
            new { AccessKeyHash = accessKeyHash, Code = code },
            cancellationToken: cancellationToken));
    }

    public async Task<CustomerTicketDetailDto?> CreatePortalTicketAsync(string accessKeyHash, CreatePortalTicketRequest request, CancellationToken cancellationToken = default)
    {
        var attachmentKeys = CustomerTicketAttachmentSql.UsableKeys(request.AttachmentKeys);
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);

        await using var transaction = await connection.BeginLockingTransactionAsync(cancellationToken);
        var customer = await FindCustomerForWriteAsync(connection, accessKeyHash, transaction, cancellationToken);
        if (customer == null)
            return null;

        var ticketId = await connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            INSERT INTO CustomerTickets
            (
                ProductId, CustomerId, Subject, Description, Status, Priority,
                CreatedAt, UpdatedAt, LastMessageAt, UnreadForOperationsCount, UnreadForCustomerCount,
                CreatedByType, UpdatedBy, IsDeleted
            )
            VALUES
            (
                @ProductId, @CustomerId, @Subject, @Description, 'open', @Priority,
                {TurkeySqlTime.Now}, {TurkeySqlTime.Now}, {TurkeySqlTime.Now}, 1, 0,
                'customer', NULL, 0
            ){connection.Dialect().ReturnIdentity()}",
            new { ProductId = customer.ProductId, CustomerId = customer.Id, request.Subject, request.Description, request.Priority },
            transaction,
            cancellationToken: cancellationToken));

        var messageId = await connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            INSERT INTO CustomerTicketMessages
            (
                TicketId, SenderType, SenderName, SenderEmail, MessageBody,
                IsDeleted, CreatedAt, CreatedBy
            )
            VALUES
            (
                @TicketId, 'customer', @SenderName, @SenderEmail, @MessageBody,
                0, {TurkeySqlTime.Now}, NULL
            ){connection.Dialect().ReturnIdentity()}",
            new
            {
                TicketId = ticketId,
                SenderName = customer.ContactName,
                SenderEmail = customer.ContactEmail,
                MessageBody = request.Description
            },
            transaction,
            cancellationToken: cancellationToken));
        await CustomerTicketAttachmentSql.LinkPendingAsync(transaction, attachmentKeys, customer.ProductId, ticketId, messageId,
            CustomerTicketSenderTypes.Customer, customer.Id, isInternal: false, cancellationToken);

        await CustomerTicketReferenceStore.AssignPublicCodeAsync(connection, ticketId, transaction, cancellationToken);

        var result = await LoadTicketAsync(connection, transaction, customer, ticketId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<CustomerTicketDetailDto?> AddPortalMessageAsync(string accessKeyHash, int ticketId, CreateTicketMessageRequest request, CancellationToken cancellationToken = default)
    {
        var attachmentKeys = CustomerTicketAttachmentSql.UsableKeys(request.AttachmentKeys);
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync(cancellationToken);
        var customer = await FindCustomerForWriteAsync(connection, accessKeyHash, transaction, cancellationToken);
        if (customer == null)
            return null;

        if (!await OwnsTicketAsync(connection, transaction, customer, ticketId, cancellationToken))
            return null;

        var messageId = await connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            INSERT INTO CustomerTicketMessages
            (
                TicketId, SenderType, SenderName, SenderEmail, MessageBody,
                IsDeleted, CreatedAt, CreatedBy
            )
            VALUES
            (
                @TicketId, 'customer', @SenderName, @SenderEmail, @MessageBody,
                0, {TurkeySqlTime.Now}, NULL
            ){connection.Dialect().ReturnIdentity()}",
            new
            {
                TicketId = ticketId,
                SenderName = customer.ContactName,
                SenderEmail = customer.ContactEmail,
                request.MessageBody
            },
            transaction: transaction, cancellationToken: cancellationToken));
        await CustomerTicketAttachmentSql.LinkPendingAsync(transaction, attachmentKeys, customer.ProductId, ticketId, messageId,
            CustomerTicketSenderTypes.Customer, customer.Id, isInternal: false, cancellationToken);

        await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE CustomerTickets
            SET UpdatedAt = {TurkeySqlTime.Now},
                LastMessageAt = {TurkeySqlTime.Now},
                Status = CASE WHEN Status IN ('resolved', 'closed') THEN 'open' ELSE 'waiting-on-operations' END,
                UnreadForOperationsCount = UnreadForOperationsCount + 1,
                UnreadForCustomerCount = 0
            WHERE Id = @TicketId
              AND CustomerId = @CustomerId AND ProductId = @ProductId
              AND IsDeleted = 0",
            new { TicketId = ticketId, CustomerId = customer.Id, ProductId = customer.ProductId },
            transaction: transaction, cancellationToken: cancellationToken));

        var result = await LoadTicketAsync(connection, transaction, customer, ticketId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<CustomerTicketDetailDto?> SetPortalTicketStatusAsync(string accessKeyHash, int ticketId, string status, string systemMessage, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync(cancellationToken);
        var customer = await FindCustomerForWriteAsync(connection, accessKeyHash, transaction, cancellationToken);
        if (customer == null)
            return null;

        if (!await OwnsTicketAsync(connection, transaction, customer, ticketId, cancellationToken))
            return null;

        // Only real transitions write: resolving an already finished ticket or reopening an active one is a no-op.
        var changed = await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE CustomerTickets
            SET Status = @Status,
                UpdatedAt = {TurkeySqlTime.Now},
                LastMessageAt = CASE WHEN @Status = 'open' THEN {TurkeySqlTime.Now} ELSE LastMessageAt END,
                UnreadForOperationsCount = UnreadForOperationsCount + 1
            WHERE Id = @TicketId
              AND CustomerId = @CustomerId AND ProductId = @ProductId
              AND IsDeleted = 0
              AND ((@Status = 'resolved' AND Status NOT IN {CustomerTicketingSql.DoneStatuses}) OR (@Status = 'open' AND Status IN {CustomerTicketingSql.DoneStatuses}))",
            new { TicketId = ticketId, CustomerId = customer.Id, ProductId = customer.ProductId, Status = status },
            transaction: transaction, cancellationToken: cancellationToken));

        if (changed > 0)
        {
            await connection.ExecuteAsync(new CommandDefinition($@"
                INSERT INTO CustomerTicketMessages
                (
                    TicketId, SenderType, SenderName, SenderEmail, MessageBody,
                    IsInternal, IsDeleted, CreatedAt, CreatedBy
                )
                VALUES
                (
                    @TicketId, 'system', @SenderName, @SenderEmail, @MessageBody,
                    0, 0, {TurkeySqlTime.Now}, NULL
                )",
                new { TicketId = ticketId, SenderName = customer.ContactName, SenderEmail = customer.ContactEmail, MessageBody = systemMessage },
                transaction: transaction, cancellationToken: cancellationToken));
        }

        var result = await LoadTicketAsync(connection, transaction, customer, ticketId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<int?> GetTicketAssigneeAsync(int productId, int ticketId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int?>(new CommandDefinition(@"
            SELECT AssignedUserId FROM CustomerTickets
            WHERE Id = @TicketId AND ProductId = @ProductId AND IsDeleted = 0",
            new { ProductId = productId, TicketId = ticketId },
            cancellationToken: cancellationToken));
    }

    private static Task<CustomerTicketCustomerDto?> FindCustomerAsync(DbConnection connection, string accessKeyHash, DbTransaction? transaction, CancellationToken cancellationToken)
        => FindCustomerAsync(connection, accessKeyHash, forWrite: false, transaction, cancellationToken);

    /// <summary>
    /// Locks the customer until the transaction ends, so the portal link cannot be renewed or switched off while the
    /// write is in progress.
    /// </summary>
    private static Task<CustomerTicketCustomerDto?> FindCustomerForWriteAsync(DbConnection connection, string accessKeyHash, DbTransaction transaction, CancellationToken cancellationToken)
        => FindCustomerAsync(connection, accessKeyHash, forWrite: true, transaction, cancellationToken);

    private static async Task<CustomerTicketCustomerDto?> FindCustomerAsync(DbConnection connection, string accessKeyHash, bool forWrite, DbTransaction? transaction, CancellationToken cancellationToken)
    {
        var dialect = connection.Dialect();
        return await connection.QueryFirstOrDefaultAsync<CustomerTicketCustomerDto>(new CommandDefinition(@"
            SELECT
                c.Id,
                c.ProductId,
                c.CompanyName,
                c.ContactName,
                c.ContactEmail,
                c.ContactPhone,
                c.Notes,
                c.IsActive,
                c.CreatedAt,
                (
                    SELECT COUNT(1)
                    FROM CustomerTickets t
                    WHERE t.CustomerId = c.Id AND t.ProductId = c.ProductId AND t.IsDeleted = 0
                ) AS TotalTicketCount,
                (
                    SELECT COUNT(1)
                    FROM CustomerTickets t
                    WHERE t.CustomerId = c.Id AND t.ProductId = c.ProductId
                      AND t.IsDeleted = 0
                      AND t.Status NOT IN ('resolved', 'closed')
                ) AS OpenTicketCount,
                (
                    SELECT MAX(m.CreatedAt)
                    FROM CustomerTicketMessages m
                    INNER JOIN CustomerTickets t ON t.Id = m.TicketId AND t.IsDeleted = 0
                    WHERE t.CustomerId = c.Id AND t.ProductId = c.ProductId AND m.IsDeleted = 0 AND m.IsInternal = 0
                ) AS LastMessageAt
            FROM CustomerTicketCustomers c" + (forWrite ? dialect.Hint("UPDLOCK,HOLDLOCK") : "") + @"
            JOIN dbo.Products product ON product.ID=c.ProductId AND product.Status=1 AND product.Deleted_At IS NULL
            WHERE c.AccessKeyHash = @AccessKeyHash
              AND c.IsActive = 1
              AND c.IsDeleted = 0" + (forWrite ? dialect.ForUpdate("c") + dialect.ForShare("product") : ""),
            new { AccessKeyHash = accessKeyHash },
            transaction: transaction, cancellationToken: cancellationToken));
    }

    /// <summary>Locks the ticket, so that a reply of the operations desk waits for this change.</summary>
    private static async Task<bool> OwnsTicketAsync(DbConnection connection, DbTransaction transaction, CustomerTicketCustomerDto customer, int ticketId, CancellationToken cancellationToken)
    {
        var dialect = connection.Dialect();
        var owned = await connection.ExecuteScalarAsync<int?>(new CommandDefinition($@"
            SELECT Id
            FROM CustomerTickets{dialect.Hint("UPDLOCK,HOLDLOCK")}
            WHERE Id = @TicketId
              AND CustomerId = @CustomerId AND ProductId = @ProductId
              AND IsDeleted = 0{dialect.ForUpdate()}",
            new { TicketId = ticketId, CustomerId = customer.Id, ProductId = customer.ProductId },
            transaction: transaction, cancellationToken: cancellationToken));
        return owned != null;
    }

    /// <summary>One ticket of the customer with its public messages and files.</summary>
    private static async Task<CustomerTicketDetailDto?> LoadTicketAsync(DbConnection connection, DbTransaction transaction, CustomerTicketCustomerDto customer, int ticketId, CancellationToken cancellationToken)
    {
        var ticket = await connection.QuerySingleOrDefaultAsync<CustomerTicketDetailDto>(new CommandDefinition(
            CustomerTicketingSql.PortalTicketProjection + " AND t.Id = @TicketId AND t.CustomerId = @CustomerId",
            new { ProductId = customer.ProductId, TicketId = ticketId, CustomerId = customer.Id },
            transaction: transaction, cancellationToken: cancellationToken));

        if (ticket == null)
            return null;
        ticket.Messages = (await connection.QueryAsync<CustomerTicketMessageDto>(new CommandDefinition(@"
            SELECT Id, TicketId, SenderType, " + CustomerTicketingSql.MessageSenderName + @", SenderEmail, MessageBody, CreatedAt
            FROM CustomerTicketMessages m
            WHERE TicketId = @TicketId AND IsDeleted = 0 AND IsInternal = 0
            ORDER BY CreatedAt ASC, Id ASC",
            new { TicketId = ticketId },
            transaction: transaction, cancellationToken: cancellationToken))).ToList();

        await AttachPortalFilesAsync(connection, new[] { ticket }, transaction, cancellationToken);
        await CustomerTicketReferenceStore.PopulateReferenceAsync(connection, customer.ProductId, ticket, transaction, cancellationToken);
        return ticket;
    }

    // Latest messages per ticket in one statement keyed by the customer: no IN-list that grows with the history.
    private static async Task LoadRecentMessagesAsync(DbConnection connection, CustomerTicketCustomerDto customer,
        List<CustomerTicketDetailDto> tickets, DbTransaction transaction, CancellationToken cancellationToken)
    {
        if (tickets.Count == 0)
            return;
        var oldest = tickets.Min(ticket => ticket.LastMessageAt ?? ticket.CreatedAt);
        var rows = await connection.QueryAsync<CustomerTicketMessageDto>(new CommandDefinition(@"
            SELECT Id, TicketId, SenderType, SenderName, SenderEmail, MessageBody, CreatedAt FROM (
                SELECT m.Id, m.TicketId, m.SenderType, " + CustomerTicketingSql.MessageSenderName + @", m.SenderEmail, m.MessageBody, m.CreatedAt,
                       ROW_NUMBER() OVER (PARTITION BY m.TicketId ORDER BY m.CreatedAt DESC, m.Id DESC) AS Recent
                FROM CustomerTicketMessages m
                JOIN CustomerTickets t ON t.Id = m.TicketId
                WHERE t.CustomerId = @CustomerId AND t.ProductId = @ProductId AND t.IsDeleted = 0
                  AND m.IsDeleted = 0 AND m.IsInternal = 0
                  AND COALESCE(t.LastMessageAt, t.CreatedAt) >= @Oldest
            ) windowed
            WHERE Recent <= @Window
            ORDER BY CreatedAt ASC, Id ASC",
            new { CustomerId = customer.Id, ProductId = customer.ProductId, Oldest = oldest.AddDays(-1), Window = PortalSessionMessageWindow },
            transaction: transaction, commandTimeout: 15, cancellationToken: cancellationToken));
        var lookup = rows.GroupBy(row => row.TicketId).ToDictionary(group => group.Key, group => group.ToList());
        foreach (var ticket in tickets)
            ticket.Messages = lookup.TryGetValue(ticket.Id, out var items) ? items : new List<CustomerTicketMessageDto>();
    }

    private static async Task AttachPortalFilesAsync(DbConnection connection, IReadOnlyCollection<CustomerTicketDetailDto> tickets, DbTransaction transaction, CancellationToken cancellationToken)
    {
        var files = await CustomerTicketAttachmentSql.LoadMessageAttachmentsAsync(connection, tickets.Select(ticket => ticket.Id).ToArray(), includeInternal: false, transaction, cancellationToken);
        if (files.Count == 0)
            return;
        foreach (var message in tickets.SelectMany(ticket => ticket.Messages))
        {
            if (files.TryGetValue(message.Id, out var messageFiles))
                message.Attachments = messageFiles;
        }
    }
}
