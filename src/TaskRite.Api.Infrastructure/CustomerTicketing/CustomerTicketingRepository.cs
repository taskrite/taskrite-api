using System.Data.Common;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.CustomerTicketing;
using TaskRite.Api.Application.CustomerTicketing.Models;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.CustomerTicketing;

public sealed class CustomerTicketingRepository : ICustomerTicketingRepository
{
    private const int DefaultPageSize = 50;
    /// <summary>Shows a product in its settings what its references look like.</summary>
    private const string SampleCode = "7KQ2M9XD";
    private static readonly TimeSpan SettingsLockTimeout = TimeSpan.FromSeconds(15);

    private readonly TaskRiteDatabase _database;

    public CustomerTicketingRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<CustomerTicketReportDto> GetReportAsync(int productId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var parameters = new { ProductId = productId };

        var customers = (await connection.QueryAsync<CustomerTicketCustomerDto>(new CommandDefinition(
            CustomerTicketingSql.NewestFirst(CustomerTicketingSql.CustomerProjection),
            parameters,
            cancellationToken: cancellationToken))).ToList();

        var tickets = (await connection.QueryAsync<CustomerTicketDetailDto>(new CommandDefinition(
            CustomerTicketingSql.NewestFirst(CustomerTicketingSql.TicketProjection),
            parameters,
            cancellationToken: cancellationToken))).ToList();

        await LoadMessagesAsync(connection, productId, tickets, cancellationToken);

        return new CustomerTicketReportDto
        {
            Totals = new
            {
                TotalCustomers = customers.Count,
                ActiveCustomers = customers.Count(x => x.IsActive),
                OpenTickets = tickets.Count(x => x.Status is "open" or "waiting-on-operations" or "waiting-on-customer"),
                WaitingOnOperations = tickets.Count(x => x.Status == "waiting-on-operations"),
                WaitingOnCustomer = tickets.Count(x => x.Status == "waiting-on-customer"),
                ResolvedTickets = tickets.Count(x => x.Status == "resolved")
            },
            Customers = customers,
            Tickets = tickets
        };
    }

    public async Task<CustomerTicketDetailDto?> GetTicketAsync(int productId, int ticketId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var ticket = await connection.QueryFirstOrDefaultAsync<CustomerTicketDetailDto>(new CommandDefinition(
            CustomerTicketingSql.TicketProjection + " AND t.Id = @TicketId",
            new { ProductId = productId, TicketId = ticketId },
            cancellationToken: cancellationToken));

        if (ticket != null)
            await LoadConversationAsync(connection, productId, ticket, cancellationToken);
        return ticket;
    }

    public async Task<CustomerTicketDetailDto?> AddOperationsMessageAsync(int productId, int ticketId, int userId, string userName, CreateTicketMessageRequest request, CancellationToken cancellationToken = default)
    {
        var attachmentKeys = CustomerTicketAttachmentSql.UsableKeys(request.AttachmentKeys);
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync(cancellationToken);
        if (!await LockTicketAsync(connection, transaction, productId, ticketId, cancellationToken))
            return null;

        var messageId = await connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            INSERT INTO CustomerTicketMessages
            (
                TicketId, SenderType, SenderName, SenderEmail, MessageBody,
                IsDeleted, CreatedAt, CreatedBy
            )
            VALUES
            (
                @TicketId, 'operations', COALESCE({CustomerTicketingSql.OperatorProfileNameForUser}, @SenderName), NULL, @MessageBody,
                0, {TurkeySqlTime.Now}, @UserId
            ){connection.Dialect().ReturnIdentity()}",
            new { TicketId = ticketId, request.MessageBody, SenderName = userName, UserId = userId },
            transaction, cancellationToken: cancellationToken));
        await CustomerTicketAttachmentSql.LinkPendingAsync(transaction, attachmentKeys, productId, ticketId, messageId,
            CustomerTicketSenderTypes.Operations, userId, isInternal: false, cancellationToken);

        await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE CustomerTickets
            SET UpdatedAt = {TurkeySqlTime.Now},
                LastMessageAt = {TurkeySqlTime.Now},
                Status = @Status,
                UnreadForCustomerCount = UnreadForCustomerCount + 1,
                UnreadForOperationsCount = 0,
                UpdatedBy = @UserId
            WHERE Id = @TicketId",
            new { TicketId = ticketId, request.Status, UserId = userId },
            transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);

        return await GetChangedTicketAsync(connection, productId, ticketId, cancellationToken);
    }

    public async Task<CustomerTicketDetailDto?> UpdateTicketAsync(int productId, int ticketId, int userId, UpdateCustomerTicketRequest request, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var affected = await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE CustomerTickets
            SET Status = COALESCE(@Status, Status),
                Priority = COALESCE(@Priority, Priority),
                UpdatedAt = {TurkeySqlTime.Now},
                UpdatedBy = @UserId
            WHERE Id = @TicketId
              AND ProductId = @ProductId
              AND IsDeleted = 0",
            new { ProductId = productId, TicketId = ticketId, request.Status, request.Priority, UserId = userId },
            cancellationToken: cancellationToken));

        return affected == 0 ? null : await GetChangedTicketAsync(connection, productId, ticketId, cancellationToken);
    }

    public async Task<CustomerDeskSummaryDto> GetDeskSummaryAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QuerySingleAsync<CustomerDeskSummaryDto>(new CommandDefinition($@"
            SELECT
                ISNULL(SUM(CASE WHEN t.Status NOT IN {CustomerTicketingSql.DoneStatuses} THEN 1 ELSE 0 END), 0) AS ""open"",
                COUNT(1) AS ""all"",
                ISNULL(SUM(CASE WHEN t.Status NOT IN {CustomerTicketingSql.DoneStatuses} AND t.AssignedUserId = @UserId THEN 1 ELSE 0 END), 0) AS Mine,
                ISNULL(SUM(CASE WHEN t.Status NOT IN {CustomerTicketingSql.DoneStatuses} AND t.AssignedUserId IS NULL THEN 1 ELSE 0 END), 0) AS Unassigned,
                ISNULL(SUM(CASE WHEN t.Status IN ('open', 'waiting-on-operations') THEN 1 ELSE 0 END), 0) AS NeedsReply,
                ISNULL(SUM(CASE WHEN t.Status = 'waiting-on-customer' THEN 1 ELSE 0 END), 0) AS WaitingOnCustomer,
                ISNULL(SUM(CASE WHEN t.Status IN {CustomerTicketingSql.DoneStatuses} THEN 1 ELSE 0 END), 0) AS Resolved,
                ISNULL(SUM(CASE WHEN t.UnreadForOperationsCount > 0 THEN 1 ELSE 0 END), 0) AS Unread,
                ISNULL(SUM(CASE WHEN t.Status NOT IN {CustomerTicketingSql.DoneStatuses} AND t.Priority = 'critical' THEN 1 ELSE 0 END), 0) AS CriticalOpen,
                (SELECT COUNT(1) FROM CustomerTicketCustomers c WHERE c.ProductId = @ProductId AND c.IsDeleted = 0) AS Customers,
                (SELECT COUNT(1) FROM CustomerTicketCustomers c WHERE c.ProductId = @ProductId AND c.IsDeleted = 0 AND c.IsActive = 1) AS ActiveCustomers
            FROM CustomerTickets t
            INNER JOIN CustomerTicketCustomers owner ON owner.Id = t.CustomerId AND owner.ProductId = t.ProductId
            WHERE t.ProductId = @ProductId
              AND t.IsDeleted = 0",
            new { ProductId = productId, UserId = userId },
            cancellationToken: cancellationToken));
    }

    public async Task<CustomerDeskTicketPageDto> ListDeskTicketsAsync(int productId, int userId, CustomerDeskTicketQuery query, CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize <= 0 ? DefaultPageSize : query.PageSize, 1, CustomerTicketRules.PageSizeMax);
        await using var connection = _database.CreateConnection();
        var filter = new CustomerDeskTicketFilter(productId, userId);
        filter.AddView(query.View);
        filter.AddProperties(query);
        AddSearch(filter, query.Search);
        filter.Parameters.Add("Offset", (page - 1) * pageSize);
        filter.Parameters.Add("PageSize", pageSize);

        var rows = (await connection.QueryAsync<DeskTicketRow>(new CommandDefinition($@"
            SELECT
                t.Id,
                t.CustomerId,
                owner.CompanyName,
                owner.ContactName,
                t.Subject,
                COALESCE(LEFT(lastMessage.MessageBody, 180), LEFT(t.Description, 180)) AS Preview,
                t.Status,
                t.Priority,
                t.AssignedUserId,
                t.CreatedAt,
                t.UpdatedAt,
                t.LastMessageAt,
                lastMessage.SenderType AS LastSenderType,
                t.UnreadForOperationsCount,
                (SELECT COUNT(1) FROM CustomerTicketMessages m WHERE m.TicketId = t.Id AND m.IsDeleted = 0 AND m.SenderType <> 'system') AS MessageCount,
                COUNT(1) OVER() AS TotalCount
            FROM CustomerTickets t
            INNER JOIN CustomerTicketCustomers owner ON owner.Id = t.CustomerId AND owner.ProductId = t.ProductId
            LEFT JOIN CustomerTicketMessages lastMessage ON lastMessage.Id = (
                SELECT m.Id
                FROM CustomerTicketMessages m
                WHERE m.TicketId = t.Id AND m.IsDeleted = 0 AND m.IsInternal = 0 AND m.SenderType <> 'system'
                ORDER BY m.CreatedAt DESC, m.Id DESC OFFSET 0 ROWS FETCH NEXT 1 ROWS ONLY)
            WHERE t.ProductId = @ProductId
              AND t.IsDeleted = 0{filter.Sql}
            ORDER BY {CustomerDeskTicketFilter.OrderBy(query.Sort)}
            OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY",
            filter.Parameters,
            cancellationToken: cancellationToken))).ToList();

        var items = rows.Select(row => row.ToDto()).ToList();
        await CustomerTicketReferenceStore.PopulateReferencesAsync(connection, productId, items, item => item.Id, (item, reference) => item.Reference = reference, transaction: null, cancellationToken);

        return new CustomerDeskTicketPageDto
        {
            Items = items,
            Total = rows.Count > 0 ? rows[0].TotalCount : 0,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<CustomerDeskTicketDetailDto?> GetDeskTicketAsync(int productId, int ticketId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var ticket = await connection.QueryFirstOrDefaultAsync<CustomerDeskTicketDetailDto>(new CommandDefinition(@"
            SELECT
                t.Id, t.CustomerId, t.Subject, t.Description, t.Status, t.Priority,
                t.AssignedUserId, t.AssignedAt, t.CreatedAt, t.UpdatedAt, t.LastMessageAt,
                t.UnreadForOperationsCount, t.UnreadForCustomerCount
            FROM CustomerTickets t
            INNER JOIN CustomerTicketCustomers owner ON owner.Id = t.CustomerId AND owner.ProductId = t.ProductId
            WHERE t.ProductId = @ProductId
              AND t.Id = @TicketId
              AND t.IsDeleted = 0",
            new { ProductId = productId, TicketId = ticketId },
            cancellationToken: cancellationToken));

        if (ticket == null)
            return null;

        ticket.Customer = await connection.QueryFirstOrDefaultAsync<CustomerTicketCustomerDto>(new CommandDefinition(
            CustomerTicketingSql.CustomerProjection + " AND c.Id = @CustomerId",
            new { ProductId = productId, CustomerId = ticket.CustomerId },
            cancellationToken: cancellationToken));

        ticket.Messages = (await connection.QueryAsync<CustomerDeskMessageDto>(new CommandDefinition(@"
            SELECT Id, TicketId, SenderType, " + CustomerTicketingSql.MessageSenderName + @", SenderEmail, MessageBody, IsInternal, CreatedAt
            FROM CustomerTicketMessages m
            WHERE TicketId = @TicketId AND IsDeleted = 0
            ORDER BY CreatedAt ASC, Id ASC",
            new { TicketId = ticketId },
            cancellationToken: cancellationToken))).ToList();

        var filesByMessage = await CustomerTicketAttachmentSql.LoadMessageAttachmentsAsync(connection, new[] { ticket.Id }, includeInternal: true, transaction: null, cancellationToken);
        foreach (var message in ticket.Messages)
        {
            if (filesByMessage.TryGetValue(message.Id, out var files))
                message.Attachments = files;
        }
        await CustomerTicketReferenceStore.PopulateReferencesAsync(connection, productId, new[] { ticket }, item => item.Id, (item, reference) => item.Reference = reference, transaction: null, cancellationToken);
        return ticket;
    }

    public async Task<int?> FindDeskTicketIdByCodeAsync(int productId, string code, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int?>(new CommandDefinition(@"
            SELECT t.Id FROM dbo.CustomerTickets t
            WHERE t.ProductId = @ProductId AND t.PublicCode = @Code AND t.IsDeleted = 0",
            new { ProductId = productId, Code = code },
            cancellationToken: cancellationToken));
    }

    public async Task<bool> AssignTicketAsync(int productId, int ticketId, int? assignedUserId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var affected = await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE CustomerTickets
            SET AssignedUserId = @AssignedUserId,
                AssignedAt = CASE WHEN @AssignedUserId IS NULL THEN NULL ELSE {TurkeySqlTime.Now} END,
                UpdatedAt = {TurkeySqlTime.Now},
                UpdatedBy = @UserId
            WHERE Id = @TicketId
              AND ProductId = @ProductId
              AND IsDeleted = 0",
            new { ProductId = productId, TicketId = ticketId, AssignedUserId = assignedUserId, UserId = userId },
            cancellationToken: cancellationToken));
        return affected > 0;
    }

    public async Task<bool> AddInternalMessageAsync(int productId, int ticketId, int userId, string senderName, string senderType, string messageBody, CancellationToken cancellationToken = default, IReadOnlyCollection<string>? attachmentKeys = null)
    {
        var usableKeys = CustomerTicketAttachmentSql.UsableKeys(attachmentKeys);
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync(cancellationToken);
        if (!await LockTicketAsync(connection, transaction, productId, ticketId, cancellationToken))
            return false;

        var messageId = await connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            INSERT INTO CustomerTicketMessages
            (
                TicketId, SenderType, SenderName, SenderEmail, MessageBody,
                IsInternal, IsDeleted, CreatedAt, CreatedBy
            )
            VALUES
            (
                @TicketId, @SenderType, CASE WHEN @SenderType = 'operations' THEN COALESCE({CustomerTicketingSql.OperatorProfileNameForUser}, @SenderName) ELSE @SenderName END, NULL, @MessageBody,
                1, 0, {TurkeySqlTime.Now}, @UserId
            ){connection.Dialect().ReturnIdentity()}",
            new
            {
                TicketId = ticketId,
                UserId = userId,
                SenderName = senderName,
                SenderType = senderType,
                MessageBody = messageBody
            },
            transaction, cancellationToken: cancellationToken));
        await CustomerTicketAttachmentSql.LinkPendingAsync(transaction, usableKeys, productId, ticketId, messageId,
            CustomerTicketSenderTypes.Operations, userId, isInternal: true, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<bool> AddPublicSystemMessageAsync(int productId, int ticketId, string messageBody, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var affected = await connection.ExecuteAsync(new CommandDefinition($@"
            INSERT INTO CustomerTicketMessages
            (
                TicketId, SenderType, SenderName, SenderEmail, MessageBody,
                IsInternal, IsDeleted, CreatedAt, CreatedBy
            )
            SELECT
                @TicketId, 'system', 'system', NULL, @MessageBody,
                0, 0, {TurkeySqlTime.Now}, NULL
            WHERE EXISTS (
                SELECT 1 FROM CustomerTickets WHERE Id = @TicketId AND ProductId = @ProductId AND IsDeleted = 0
            );",
            new { ProductId = productId, TicketId = ticketId, MessageBody = messageBody },
            cancellationToken: cancellationToken));
        return affected > 0;
    }

    public async Task<bool> MarkTicketReadAsync(int productId, int ticketId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var affected = await connection.ExecuteAsync(new CommandDefinition(@"
            UPDATE CustomerTickets
            SET UnreadForOperationsCount = 0
            WHERE Id = @TicketId
              AND ProductId = @ProductId
              AND IsDeleted = 0",
            new { ProductId = productId, TicketId = ticketId },
            cancellationToken: cancellationToken));
        return affected > 0;
    }

    public async Task<CustomerTicketSettingsDto> GetSettingsAsync(int productId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var prefix = await CustomerTicketReferenceStore.ReadPrefixAsync(connection, productId, null, cancellationToken);
        return new CustomerTicketSettingsDto
        {
            TicketPrefix = prefix,
            SampleReference = CustomerTicketReference.Format(prefix, SampleCode),
            IsConfigurable = true
        };
    }

    public async Task<bool> SaveTicketPrefixAsync(int productId, int userId, string prefix, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync(cancellationToken);
        // The first prefix of a product has no row to lock yet.
        if (!await transaction.LockAsync("TaskRite:CustomerTicketSettings:" + productId, SettingsLockTimeout, cancellationToken))
            throw new TimeoutException("The customer ticket settings of the product are still being changed.");
        var parameters = new { ProductId = productId, Prefix = prefix, UserId = userId };
        var updated = await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE dbo.CustomerTicketSettings SET TicketPrefix = @Prefix, UpdatedAt = SYSUTCDATETIME(), UpdatedBy = @UserId WHERE ProductId = @ProductId",
            parameters, transaction, cancellationToken: cancellationToken));
        if (updated == 0)
        {
            await connection.ExecuteAsync(new CommandDefinition(
                "INSERT INTO dbo.CustomerTicketSettings (ProductId, TicketPrefix, UpdatedAt, UpdatedBy) VALUES (@ProductId, @Prefix, SYSUTCDATETIME(), @UserId)",
                parameters, transaction, cancellationToken: cancellationToken));
        }
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>Keeps the ticket while a message is added. False when the product has no such ticket.</summary>
    private static async Task<bool> LockTicketAsync(DbConnection connection, DbTransaction transaction, int productId, int ticketId, CancellationToken cancellationToken)
    {
        var dialect = connection.Dialect();
        return await connection.ExecuteScalarAsync<int?>(new CommandDefinition($@"
            SELECT Id FROM CustomerTickets{dialect.Hint("UPDLOCK,HOLDLOCK")}
            WHERE Id = @TicketId AND ProductId = @ProductId AND IsDeleted = 0{dialect.ForUpdate()}",
            new { ProductId = productId, TicketId = ticketId },
            transaction, cancellationToken: cancellationToken)) != null;
    }

    /// <summary>The ticket after a change; it must still exist.</summary>
    private static async Task<CustomerTicketDetailDto> GetChangedTicketAsync(DbConnection connection, int productId, int ticketId, CancellationToken cancellationToken)
    {
        var ticket = await connection.QuerySingleAsync<CustomerTicketDetailDto>(new CommandDefinition(
            CustomerTicketingSql.TicketProjection + " AND t.Id = @TicketId",
            new { ProductId = productId, TicketId = ticketId },
            cancellationToken: cancellationToken));

        await LoadConversationAsync(connection, productId, ticket, cancellationToken);
        return ticket;
    }

    /// <summary>Adds all messages, internal notes included, and the reference to a loaded ticket.</summary>
    private static async Task LoadConversationAsync(DbConnection connection, int productId, CustomerTicketDetailDto ticket, CancellationToken cancellationToken)
    {
        ticket.Messages = (await connection.QueryAsync<CustomerTicketMessageDto>(new CommandDefinition(@"
            SELECT Id, TicketId, SenderType, " + CustomerTicketingSql.MessageSenderName + @", SenderEmail, MessageBody, IsInternal, CreatedAt
            FROM CustomerTicketMessages m
            WHERE TicketId = @TicketId AND IsDeleted = 0
            ORDER BY CreatedAt ASC, Id ASC",
            new { TicketId = ticket.Id },
            cancellationToken: cancellationToken))).ToList();

        await CustomerTicketReferenceStore.PopulateReferenceAsync(connection, productId, ticket, transaction: null, cancellationToken);
    }

    /// <summary>Adds all messages, internal notes included. Read by product, because a list of ticket ids can exceed SQL Server's parameter limit.</summary>
    private static async Task LoadMessagesAsync(DbConnection connection, int productId, List<CustomerTicketDetailDto> tickets, CancellationToken cancellationToken)
    {
        if (tickets.Count == 0)
            return;

        var messageLookup = (await connection.QueryAsync<CustomerTicketMessageDto>(new CommandDefinition(@"
            SELECT m.Id, m.TicketId, m.SenderType, " + CustomerTicketingSql.MessageSenderName + @", m.SenderEmail, m.MessageBody, m.IsInternal, m.CreatedAt
            FROM CustomerTicketMessages m
            INNER JOIN CustomerTickets t ON t.Id = m.TicketId
            WHERE t.ProductId = @ProductId AND t.IsDeleted = 0 AND m.IsDeleted = 0
            ORDER BY m.CreatedAt ASC, m.Id ASC",
            new { ProductId = productId },
            cancellationToken: cancellationToken)))
            .GroupBy(x => x.TicketId)
            .ToDictionary(g => g.Key, g => g.ToList());

        foreach (var ticket in tickets)
        {
            ticket.Messages = messageLookup.TryGetValue(ticket.Id, out var items) ? items : new List<CustomerTicketMessageDto>();
        }
    }

    private static void AddSearch(CustomerDeskTicketFilter filter, string? searchText)
    {
        var search = CustomerTicketRules.NormalizeSearch(searchText);
        if (search != null)
            filter.AddSearch(search, CustomerTicketReference.TryExtractCode(search));
    }

    internal sealed class DeskTicketRow
    {
        public int Id { get; set; }
        public int CustomerId { get; set; }
        public string CompanyName { get; set; } = "";
        public string ContactName { get; set; } = "";
        public string Subject { get; set; } = "";
        public string? Preview { get; set; }
        public string Status { get; set; } = "open";
        public string Priority { get; set; } = "medium";
        public int? AssignedUserId { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
        public DateTime? LastMessageAt { get; set; }
        public string? LastSenderType { get; set; }
        public int UnreadForOperationsCount { get; set; }
        public int MessageCount { get; set; }
        public int TotalCount { get; set; }

        public CustomerDeskTicketListItemDto ToDto() => new()
        {
            Id = Id,
            CustomerId = CustomerId,
            CompanyName = CompanyName,
            ContactName = ContactName,
            Subject = Subject,
            Preview = (Preview ?? "").Replace("\r", " ").Replace("\n", " ").Trim(),
            Status = Status,
            Priority = Priority,
            AssignedUserId = AssignedUserId,
            CreatedAt = CreatedAt,
            UpdatedAt = UpdatedAt,
            LastMessageAt = LastMessageAt,
            LastSenderType = LastSenderType,
            UnreadForOperationsCount = UnreadForOperationsCount,
            MessageCount = MessageCount
        };
    }
}
