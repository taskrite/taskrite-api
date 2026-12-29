using System.Data.Common;
using System.Diagnostics;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.SupportOperations;

namespace TaskRite.Api.Infrastructure.SupportTickets;

public sealed class SupportTicketResponseRepository : ISupportTicketResponseRepository
{
    private const int HistoryNoteLength = 120;

    private readonly INotificationDispatcher? _notifications;
    private readonly ILogger<SupportTicketResponseRepository>? _logger;
    private readonly TaskRiteDatabase _database;
    private readonly bool _supportOperations;
    private readonly IConfiguration _configuration;

    public SupportTicketResponseRepository(
        IConfiguration configuration,
        INotificationDispatcher? notifications = null,
        ILogger<SupportTicketResponseRepository>? logger = null)
    {
        _supportOperations = SupportOperationsSettings.IsEnabled(configuration);
        _configuration = configuration;
        _notifications = notifications;
        _logger = logger;
        _database = TaskRiteDatabase.From(configuration);
    }

    // A missing table is re-checked at most once a minute so a migration applied while running is picked up;
    // a present table is cached for the process lifetime (the migration is forward-only).
    private static readonly TimeSpan ReceiptSchemaRecheck = TimeSpan.FromMinutes(1);
    private static bool _receiptSchemaPresent;
    private static long _receiptSchemaCheckedAt = long.MinValue;

    public async Task<bool> ReplyReceiptSchemaAvailableAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _receiptSchemaPresent))
            return true;
        var checkedAt = Interlocked.Read(ref _receiptSchemaCheckedAt);
        if (checkedAt != long.MinValue && Stopwatch.GetElapsedTime(checkedAt) < ReceiptSchemaRecheck)
            return false;
        try
        {
            await using var connection = _database.CreateConnection();
            var present = await SupportTicketReplyReceiptStore.SchemaExistsAsync(connection, null, cancellationToken);
            if (present)
                Volatile.Write(ref _receiptSchemaPresent, true);
            Interlocked.Exchange(ref _receiptSchemaCheckedAt, Stopwatch.GetTimestamp());
            return present;
        }
        catch (DbException ex)
        {
            return ReceiptProbeFailed(ex);
        }
        catch (InvalidOperationException ex)
        {
            return ReceiptProbeFailed(ex);
        }
    }

    private bool ReceiptProbeFailed(Exception ex)
    {
        _logger?.LogWarning("FailureType={FailureType} Reply receipt schema probe failed; receipts are not advertised.", FailureCode.Of(ex));
        return false;
    }

    public async Task<bool> CanAccessTicketAsync(int productId, int ticketId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await InteractiveTicketAuthorization.CanReadAsync(connection, productId, ticketId, userId, cancellationToken);
    }

    public async Task<TicketActorContext> GetActorContextAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await SupportTicketActorReader.ReadContextAsync(connection, productId, userId, cancellationToken);
    }

    public async Task<int> AddResponseAsync(int productId, int ticketId, int userId, string content, TicketActorContext actor, CancellationToken cancellationToken = default)
    {
        var result = await WriteResponseAsync(productId, ticketId, userId, content, actor, null, cancellationToken);
        if (result.Status == TicketReplyWriteStatus.Forbidden)
            throw new UnauthorizedAccessException("Ticket response access changed.");
        if (result.Status == TicketReplyWriteStatus.NotFound)
            throw new InvalidOperationException("Ticket is unavailable in the current product.");
        return result.ResponseId;
    }

    public Task<TicketReplyWrite> AddResponseWithReceiptAsync(int productId, int ticketId, int userId, string content, TicketActorContext actor, string key, CancellationToken cancellationToken = default)
        => WriteResponseAsync(productId, ticketId, userId, content, actor, key, cancellationToken);

    /// <summary>Stores a public reply. With an idempotency key, a repeated request returns the first reply instead.</summary>
    private async Task<TicketReplyWrite> WriteResponseAsync(int productId, int ticketId, int userId, string content, TicketActorContext actor, string? key, CancellationToken cancellationToken)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync(cancellationToken);
        var committed = false;

        try
        {
            var authorization = await AuthorizeMutationAsync(connection, transaction, productId, ticketId, userId, cancellationToken);
            if (authorization.Failure.HasValue)
                return new(authorization.Failure.Value);

            ReplyReceipt? receipt = null;
            if (key is not null)
            {
                // Authorization and the ticket lock also apply to legacy writes/deletes.
                // An account remains required only for account-scoped receipts.
                if (authorization.AccountId is not > 0)
                    return new(TicketReplyWriteStatus.Forbidden);
                if (!await SupportTicketReplyReceiptStore.SchemaExistsAsync(connection, transaction, cancellationToken))
                    throw new SupportTicketReceiptUnavailableException();

                receipt = ReplyReceipt.For(authorization.AccountId.Value, productId, ticketId, userId, key, content);
                var earlierWrite = await SupportTicketReplyReceiptStore.FindEarlierWriteAsync(connection, transaction, receipt, cancellationToken);
                if (earlierWrite is not null)
                    return earlierWrite;
            }

            var responseId = await InsertResponseAsync(connection, transaction, productId, ticketId, userId, content, actor, cancellationToken);
            if (receipt is not null)
                await SupportTicketReplyReceiptStore.SaveAsync(connection, transaction, receipt, responseId, cancellationToken);

            // With the transactional outbox enabled the requester notification intent commits atomically with
            // the reply; the outbox worker re-checks the recipient's ticket access at delivery time.
            var outboxCaptured = await SupportTicketReplyNotification.CaptureAsync(_configuration, connection, transaction,
                productId, ticketId, responseId, userId, cancellationToken);

            await transaction.CommitAsync(cancellationToken);
            committed = true;
            if (!outboxCaptured)
                await NotifyRequesterAsync(connection, productId, ticketId, userId);
            return new(TicketReplyWriteStatus.Created, responseId);
        }
        catch
        {
            if (!committed && transaction.Connection is not null)
            {
                try
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                }
                catch (InvalidOperationException) { /* Commit may have succeeded before the connection reported failure. */ }
                catch (DbException) { /* Preserve the original failure. Disposal releases the connection. */ }
            }
            throw;
        }
    }

    /// <summary>Writes the reply, its history entry and the ticket's new update time.</summary>
    private static async Task<int> InsertResponseAsync(
        DbConnection connection,
        DbTransaction transaction,
        int productId,
        int ticketId,
        int userId,
        string content,
        TicketActorContext actor,
        CancellationToken cancellationToken)
    {
        var responseId = await connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            INSERT INTO Support_Ticket_Responses
                (Ticket_ID, Content, Created_By, Created_At, Is_Deleted)
            VALUES
                (@TicketId, @Content, @CreatedBy, {TurkeySqlTime.Now}, 0){connection.Dialect().ReturnIdentity("ID")}",
            new { TicketId = ticketId, Content = content, CreatedBy = userId },
            transaction,
            cancellationToken: cancellationToken));

        var isAgentResponse = await IsAgentResponseAsync(connection, transaction, productId, ticketId, userId, cancellationToken);
        await SupportTicketHistoryWriter.InsertAsync(connection, transaction,
            new SupportTicketHistoryEntry(ticketId, "response_added", userId, actor.ActorName, actor.DepartmentName)
            {
                FieldChanged = isAgentResponse ? "public_agent_response" : "public_requester_response",
                NewValue = responseId.ToString(),
                Notes = Truncate(content, HistoryNoteLength)
            }, cancellationToken);

        await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE dbo.Support_Tickets_Interactive
            SET Updated_At = {TurkeySqlTime.Now}
            WHERE ID = @TicketId AND Product_ID = @ProductId",
            new { TicketId = ticketId, ProductId = productId },
            transaction,
            cancellationToken: cancellationToken));
        return responseId;
    }

    /// <summary>
    /// True when the author answers for the target department (or as assignee), which stops the first response clock.
    /// The answer is stored in the history entry while the ticket lock is held, so later membership changes cannot
    /// rewrite it. This endpoint creates public human replies; mail notes and system events use other paths.
    /// </summary>
    private static Task<bool> IsAgentResponseAsync(DbConnection connection, DbTransaction transaction, int productId, int ticketId, int userId, CancellationToken cancellationToken)
        => connection.ExecuteScalarAsync<bool>(new CommandDefinition(@"
            SELECT CAST(CASE WHEN EXISTS (
                SELECT 1 FROM dbo.Support_Tickets_Interactive st
                JOIN dbo.Products p ON p.ID=st.Product_ID
                JOIN dbo.Users u ON u.ID=@UserId AND u.Is_Active=1 AND u.Is_Delete=0
                WHERE st.ID=@TicketId AND st.Product_ID=@ProductId AND st.Created_By<>@UserId
                  AND " + ProductMembershipAccess.EligibleMemberPredicate + @"
                  AND (st.Assigned_To=@UserId OR EXISTS (
                    SELECT 1 FROM dbo.Department_Users du JOIN dbo.Departments d ON d.ID=du.Department_ID
                    WHERE du.User_ID=@UserId AND du.Is_Deleted=0 AND d.ID=st.To_Department
                      AND d.Product_ID=@ProductId AND d.Is_Deleted=0))
            ) THEN 1 ELSE 0 END AS bit)",
            new { TicketId = ticketId, ProductId = productId, UserId = userId },
            transaction,
            cancellationToken: cancellationToken));

    /// <summary>
    /// Direct notification for installations without the outbox. The reply has committed, so a failure here is only logged.
    /// </summary>
    private async Task NotifyRequesterAsync(DbConnection connection, int productId, int ticketId, int authorId)
    {
        try
        {
            var requesterId = await connection.QuerySingleOrDefaultAsync<int?>(
                "SELECT Created_By FROM dbo.Support_Tickets_Interactive WHERE ID=@ticketId AND Product_ID=@productId AND Is_Deleted=0",
                new { ticketId, productId });
            if (_notifications == null || requesterId is not > 0 || requesterId == authorId)
                return;
            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId, requesterId.Value)
                || !await CanAccessTicketAsync(productId, ticketId, requesterId.Value, CancellationToken.None))
                return;

            await _notifications.DispatchAsync(new CreateNotificationMessage
            {
                ProductId = 0,
                UserIds = new[] { requesterId.Value },
                Icon = SupportTicketReplyNotification.Icon,
                Category = "support",
                SupportTicketId = _supportOperations ? ticketId : null,
                Title = SupportTicketReplyNotification.Title,
                Content = SupportTicketReplyNotification.Content,
                ActionUrl = SupportTicketReplyNotification.ActionUrl(productId, ticketId)
            }, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("FailureType={FailureType} Ticket reply notification failed for ticket {TicketId}.", FailureCode.Of(ex), ticketId);
        }
    }

    public async Task<string?> DeleteResponseAsync(int productId, int ticketId, int responseId, int userId, TicketActorContext actor, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync(cancellationToken);

        try
        {
            var authorization = await AuthorizeMutationAsync(connection, transaction, productId, ticketId, userId, cancellationToken);
            if (authorization.Failure == TicketReplyWriteStatus.Forbidden)
                throw new UnauthorizedAccessException("Ticket response access changed.");
            if (authorization.Failure == TicketReplyWriteStatus.NotFound)
                return null;

            var deletedContent = await connection.ExecuteScalarAsync<string?>(new CommandDefinition(@"
                SELECT Content
                FROM Support_Ticket_Responses
                WHERE ID = @ResponseId
                  AND Ticket_ID = @TicketId
                  AND Is_Deleted = 0
                  AND CHARINDEX('[[INTERNAL_NOTE]]',ISNULL(Content,'') COLLATE Latin1_General_100_CI_AS)=0",
                new { TicketId = ticketId, ResponseId = responseId },
                transaction,
                cancellationToken: cancellationToken));

            if (deletedContent == null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return null;
            }

            if (!await CanDeleteResponseAsync(connection, transaction, productId, responseId, userId, cancellationToken))
                throw new UnauthorizedAccessException("Only the author or a ticket manager may delete a response.");

            var affected = await connection.ExecuteAsync(new CommandDefinition(@"
                UPDATE Support_Ticket_Responses
                SET Is_Deleted = 1
                WHERE ID = @ResponseId
                  AND Ticket_ID = @TicketId
                  AND Is_Deleted = 0
                  AND CHARINDEX('[[INTERNAL_NOTE]]',ISNULL(Content,'') COLLATE Latin1_General_100_CI_AS)=0",
                new { TicketId = ticketId, ResponseId = responseId },
                transaction,
                cancellationToken: cancellationToken));

            if (affected == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                return null;
            }

            await SupportTicketHistoryWriter.InsertAsync(connection, transaction,
                new SupportTicketHistoryEntry(ticketId, "response_deleted", userId, actor.ActorName, actor.DepartmentName)
                {
                    FieldChanged = "response",
                    OldValue = responseId.ToString(),
                    Notes = deletedContent
                }, cancellationToken);

            await transaction.CommitAsync(cancellationToken);
            return deletedContent;
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    /// <summary>The author, or a member who may assign support tickets.</summary>
    private static async Task<bool> CanDeleteResponseAsync(DbConnection connection, DbTransaction transaction, int productId, int responseId, int userId, CancellationToken cancellationToken)
    {
        var authorId = await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
            "SELECT Created_By FROM Support_Ticket_Responses WHERE ID = @ResponseId",
            new { ResponseId = responseId }, transaction, cancellationToken: cancellationToken));
        return authorId == userId
            || await connection.ExecuteScalarAsync<bool>(new CommandDefinition(MemberPermissionSql.ManageSupportTickets,
                new { ProductId = productId, UserId = userId }, transaction, cancellationToken: cancellationToken));
    }

    private sealed class AuthorizedTicketScope
    {
        public int? AccountId { get; set; }
    }

    private static async Task<(TicketReplyWriteStatus? Failure, int? AccountId)> AuthorizeMutationAsync(
        DbConnection connection, DbTransaction transaction, int productId, int ticketId, int userId, CancellationToken cancellationToken)
    {
        // Lock order matches membership writers: product gate -> membership/user ->
        // department places -> ticket -> response/receipt. Only a shared product gate:
        // different tickets can write concurrently. No network work inside this fence.
        if (!await ProductMembershipMutationLock.TryAcquireSharedAsync(transaction, productId, cancellationToken)
            || !await ProductMutationAccess.AuthorizeAsync(connection, transaction, productId, userId, cancellationToken: cancellationToken))
            return (TicketReplyWriteStatus.Forbidden, null);
        await SupportTicketAccessLocks.HoldDepartmentsAsync(transaction, productId, userId, cancellationToken);

        var dialect = connection.Dialect();
        var ticket = await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
            $"SELECT ID FROM dbo.Support_Tickets_Interactive{dialect.Hint("UPDLOCK,HOLDLOCK")}WHERE ID=@ticketId AND Product_ID=@productId AND Is_Deleted=0{dialect.ForUpdate()}",
            new { ticketId, productId }, transaction, cancellationToken: cancellationToken));
        if (!ticket.HasValue)
            return (TicketReplyWriteStatus.NotFound, null);

        // Membership, user, department places and ticket stay locked to commit;
        // a previously committed revocation denies here.
        var scope = await connection.QuerySingleOrDefaultAsync<AuthorizedTicketScope>(new CommandDefinition(@"
            SELECT product.AccountId
            FROM dbo.Support_Tickets_Interactive st
            JOIN dbo.Products product ON product.ID=st.Product_ID
            WHERE st.ID=@ticketId AND st.Product_ID=@productId AND " + InteractiveTicketAuthorization.VisiblePredicate,
            new { ticketId, productId, userId }, transaction, cancellationToken: cancellationToken));
        return scope is null ? (TicketReplyWriteStatus.Forbidden, null) : (null, scope.AccountId);
    }

    private static string Truncate(string value, int maxLength)
    {
        return value.Length <= maxLength ? value : value[..maxLength] + "...";
    }
}
