using System.Data;
using System.Data.Common;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.SupportOperations;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Realtime;
using TaskRite.Api.Infrastructure.SupportTickets;
using static TaskRite.Api.Infrastructure.SupportOperations.SupportOperationsDatabase;

namespace TaskRite.Api.Infrastructure.SupportOperations;

/// <summary>
/// Raises SLA warnings, breaches and escalations. Every open ticket has one schedule row per SLA target; a cycle
/// leases due rows one at a time, so several application instances can share the work.
/// </summary>
public sealed class SupportEscalations(SupportOperationsDatabase database, IRealtimeNotifier hub)
{
    private const string FirstResponseTarget = "FirstResponse";
    private const string ResolutionTarget = "Resolution";
    private const int MaxLeasesPerCycle = 5;
    private const int RetryBaseSeconds = 15;
    private const int MaxRetrySeconds = 900;
    private const int MaxRetryDoublings = 5;

    private static string SelectTicket(SqlDialect dialect) => $"""
        SELECT st.ID Id,st.Product_ID ProductId,st.Status,st.Priority,st.Assigned_To AssignedUserId,st.Created_At CreatedAt,
        {InteractiveTicketSlaSql.FirstResponseAt} OperationalResponseAt,
        p.Enabled,p.WarningMinutes,p.EscalationMinutes,p.NotifyAssignee,p.RecipientUserIds,p.Version
        FROM dbo.Support_Tickets st{dialect.Hint("UPDLOCK")}JOIN dbo.SupportEscalationPolicies p{dialect.Hint("REPEATABLEREAD")}ON p.ProductId=st.Product_ID AND st.EmailMailboxId IS NULL
        JOIN dbo.Products product ON product.ID=st.Product_ID AND product.Deleted_At IS NULL
        """;

    public async Task Cycle(CancellationToken ct)
    {
        await using var connection = await database.OpenAsync(ct);
        await ScheduleNewTicketsAsync(connection, ct);

        for (var i = 0; i < MaxLeasesPerCycle; i++)
        {
            var lease = await LeaseNextAsync(connection, ct);
            if (lease is null)
                break;
            try
            {
                await EvaluateAsync(connection, lease, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                await ReleaseForRetryAsync(connection, lease, ct);
                throw;
            }
        }

        var dialect = connection.Dialect();
        await connection.ExecuteAsync(Command($"""
            DELETE FROM dbo.SupportReplyPresence WHERE ExpiresAt<SYSUTCDATETIME() AND ConnectionId IN (
                SELECT {dialect.Top("100")} ConnectionId FROM dbo.SupportReplyPresence WHERE ExpiresAt<SYSUTCDATETIME() ORDER BY ExpiresAt{dialect.Limit("100")})
            """, null, ct));
    }

    // The schedule itself is the durable scan cursor: a bounded number of tickets is admitted per cycle,
    // and admitted tickets are then re-evaluated under recurring leases.
    private static async Task ScheduleNewTicketsAsync(DbConnection connection, CancellationToken ct)
    {
        await using var tx = await BeginAsync(connection, ct);
        // Whoever holds the lock admits the same tickets.
        if (!await tx.LockAsync("TaskRite:SupportEscalationSchedule", TimeSpan.Zero, ct))
            return;
        var dialect = connection.Dialect();
        var tickets = await connection.QueryAsync<EscalationTicket>(Command(SelectTicket(dialect) + $"""
             WHERE p.Enabled=1 AND st.Is_Deleted=0
             AND NOT EXISTS(SELECT 1 FROM dbo.SupportEscalationSchedule q WHERE q.TicketId=st.ID)
             ORDER BY st.ID OFFSET 0 ROWS FETCH NEXT 20 ROWS ONLY{dialect.ForUpdate("st")}{dialect.ForShare("p, product")}
            """, null, ct, tx));
        foreach (var ticket in tickets)
        {
            foreach (var (target, deadline) in await ReadDeadlinesAsync(connection, tx, ticket, ct))
            {
                await connection.ExecuteAsync(Command(
                    "INSERT INTO dbo.SupportEscalationSchedule(TicketId,Target,Deadline,AvailableAt) VALUES(@Id,@target,@deadline,SYSUTCDATETIME())",
                    new { ticket.Id, target, deadline }, ct, tx));
            }
        }
        await tx.CommitAsync(ct);
    }

    private static async Task<Lease?> LeaseNextAsync(DbConnection connection, CancellationToken ct)
    {
        await using var tx = await BeginAsync(connection, ct);
        var sql = connection.Dialect().Provider == DatabaseProvider.PostgreSql ? LeaseNextPostgreSql : LeaseNextSqlServer;
        var lease = await connection.QuerySingleOrDefaultAsync<Lease>(Command(sql, null, ct, tx));
        await tx.CommitAsync(ct);
        return lease;
    }

    /// <summary>
    /// Read Committed with explicit row locks. Serializable would also hold every reply and history entry that was read
    /// until the end, and block replies to other tickets, which in turn block this transaction. The level is always
    /// named: on SQL Server a connection keeps the one of its last transaction, and READPAST does not accept Serializable.
    /// </summary>
    private static ValueTask<DbTransaction> BeginAsync(DbConnection connection, CancellationToken ct)
        => connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

    private const string LeaseNextPostgreSql = """
        WITH due AS (SELECT TicketId,Target FROM dbo.SupportEscalationSchedule
         WHERE AvailableAt<=SYSUTCDATETIME() AND (LeaseUntil IS NULL OR LeaseUntil<SYSUTCDATETIME()) ORDER BY AvailableAt,TicketId LIMIT 1 FOR UPDATE SKIP LOCKED)
        UPDATE dbo.SupportEscalationSchedule q SET LeaseToken=NEWID(),LeaseUntil=SYSUTCDATETIME()+interval '60 seconds',Generation=q.Generation+1,Attempts=q.Attempts+1
        FROM due WHERE q.TicketId=due.TicketId AND q.Target=due.Target
        RETURNING q.TicketId,q.Target,q.LeaseToken,q.Generation,q.Attempts
        """;

    // SQL Server only: the counterpart of the text above.
    private const string LeaseNextSqlServer = """
            WITH due AS(SELECT TOP(1) * FROM dbo.SupportEscalationSchedule WITH(UPDLOCK,READPAST,ROWLOCK)
             WHERE AvailableAt<=SYSUTCDATETIME() AND (LeaseUntil IS NULL OR LeaseUntil<SYSUTCDATETIME()) ORDER BY AvailableAt,TicketId)
            UPDATE due SET LeaseToken=NEWID(),LeaseUntil=DATEADD(second,60,SYSUTCDATETIME()),Generation=Generation+1,Attempts=Attempts+1
            OUTPUT inserted.TicketId,inserted.Target,inserted.LeaseToken,inserted.Generation,inserted.Attempts;
            """;

    private static Task ReleaseForRetryAsync(DbConnection connection, Lease lease, CancellationToken ct)
        => connection.ExecuteAsync(Command($"""
            UPDATE dbo.SupportEscalationSchedule
            SET AvailableAt={connection.Dialect().DateAdd("second", "@delay", "SYSUTCDATETIME()")},LeaseUntil=NULL,LeaseToken=NULL,LastCode='cycle_retry'
            WHERE TicketId=@TicketId AND Target=@Target AND LeaseToken=@LeaseToken AND Generation=@Generation AND LeaseUntil>SYSUTCDATETIME()
            """,
            new { lease.TicketId, lease.Target, lease.LeaseToken, lease.Generation, delay = RetryDelaySeconds(lease.Attempts) }, ct));

    private static int RetryDelaySeconds(int attempts)
        => Math.Min(MaxRetrySeconds, RetryBaseSeconds * (1 << Math.Min(attempts, MaxRetryDoublings)));

    private async Task EvaluateAsync(DbConnection connection, Lease lease, CancellationToken ct)
    {
        await using var tx = await BeginAsync(connection, ct);
        var dialect = connection.Dialect();
        var scheduledDeadline = await connection.QuerySingleOrDefaultAsync<DateTimeOffset?>(Command($"""
            SELECT Deadline FROM dbo.SupportEscalationSchedule{dialect.Hint("UPDLOCK,HOLDLOCK")}
            WHERE TicketId=@TicketId AND Target=@Target AND LeaseToken=@LeaseToken AND Generation=@Generation AND LeaseUntil>SYSUTCDATETIME(){dialect.ForUpdate()}
            """, lease, ct, tx));
        if (!scheduledDeadline.HasValue)
            return;

        var deadline = scheduledDeadline.Value;
        // Replies lock the ticket. Waiting for them here lets the next statement see the last reply.
        await connection.ExecuteAsync(Command(
            $"SELECT ID FROM dbo.Support_Tickets{dialect.Hint("UPDLOCK,HOLDLOCK")}WHERE ID=@TicketId{dialect.ForUpdate()}", new { lease.TicketId }, ct, tx));
        var ticket = await connection.QuerySingleOrDefaultAsync<EscalationTicket>(Command(
            SelectTicket(dialect) + $" WHERE st.ID=@TicketId AND st.Is_Deleted=0{dialect.ForShare("p, product")}", new { lease.TicketId }, ct, tx));
        var eventsRaised = false;
        if (ticket is not null && ticket.Enabled && !SupportOperationsPolicy.Closed(ticket.Status))
        {
            // A deadline recalculated from the current SLA targets can only become earlier, never later.
            var currentDeadline = (await ReadDeadlinesAsync(connection, tx, ticket, ct))[lease.Target];
            if (currentDeadline < deadline)
                deadline = currentDeadline;
            eventsRaised = await RaiseDueEventsAsync(connection, tx, ticket, lease.Target, deadline, ct);
        }

        await CompleteLeaseAsync(connection, tx, lease, deadline, ct);
        await tx.CommitAsync(ct);
        if (eventsRaised && ticket is not null)
            await hub.Clients.Group("product_" + ticket.ProductId).SendAsync("SupportTicketChanged", new { ProductId = ticket.ProductId }, ct);
    }

    /// <summary>Records and announces every event that is due and was not raised before. True when there was one.</summary>
    private static async Task<bool> RaiseDueEventsAsync(DbConnection connection, DbTransaction tx, EscalationTicket ticket, string target, DateTimeOffset deadline, CancellationToken ct)
    {
        var completed = target == FirstResponseTarget
            && ticket.OperationalResponseAt.HasValue
            && TurkeyTime.ToOffset(ticket.OperationalResponseAt.Value) <= deadline;
        var now = await connection.ExecuteScalarAsync<DateTimeOffset>(Command("SELECT SYSDATETIMEOFFSET()", null, ct, tx));
        var latestEvent = SupportOperationsPolicy.Due(now, deadline, completed, ticket.WarningMinutes, ticket.EscalationMinutes);

        var raised = false;
        foreach (var eventType in EventsUpTo(latestEvent))
        {
            var inserted = await connection.ExecuteAsync(Command($"""
                INSERT INTO dbo.SupportEscalationEvents(TicketId,Target,Deadline,EventType,PolicyVersion)
                SELECT @TicketId,@Target,@deadline,@eventType,@Version
                WHERE NOT EXISTS(SELECT 1 FROM dbo.SupportEscalationEvents{connection.Dialect().Hint("UPDLOCK,HOLDLOCK")}
                    WHERE TicketId=@TicketId AND Target=@Target AND Deadline=@deadline AND EventType=@eventType)
                """,
                new { TicketId = ticket.Id, Target = target, deadline, eventType, ticket.Version }, ct, tx));
            if (inserted == 0)
                continue;

            raised = true;
            await SupportOperationNotifications.Append(connection, tx, ticket.Id, eventType, $"{target}:{deadline.UtcTicks}", null, ct, Recipients(ticket));
            await connection.ExecuteAsync(Command($"""
                INSERT INTO dbo.Support_Ticket_History(Ticket_ID,Action_Type,Actor_User_ID,Actor_Name,Notes,Created_At)
                VALUES(@Id,'sla_escalation',NULL,'Support operations',@notes,{TurkeySqlTime.Now})
                """,
                new { ticket.Id, notes = $"{target}: {eventType}; policy {ticket.Version}" }, ct, tx));
        }
        return raised;
    }

    // Catch up breach before escalation after an outage; never fabricate an overdue warning.
    private static string[] EventsUpTo(string? latestEvent) => latestEvent switch
    {
        null => [],
        SupportOperationsPolicy.SlaEscalated => [SupportOperationsPolicy.SlaBreached, SupportOperationsPolicy.SlaEscalated],
        _ => [latestEvent]
    };

    private static int[] Recipients(EscalationTicket ticket)
    {
        var recipients = JsonSerializer.Deserialize<int[]>(ticket.RecipientUserIds) ?? [];
        return ticket.NotifyAssignee && ticket.AssignedUserId.HasValue
            ? recipients.Append(ticket.AssignedUserId.Value).Distinct().ToArray()
            : recipients;
    }

    /// <summary>Schedules the next evaluation. Fails when another worker took over the lease in the meantime.</summary>
    private static async Task CompleteLeaseAsync(DbConnection connection, DbTransaction tx, Lease lease, DateTimeOffset deadline, CancellationToken ct)
    {
        var updated = await connection.ExecuteAsync(Command($"""
            UPDATE dbo.SupportEscalationSchedule
            SET Deadline=@deadline,AvailableAt={connection.Dialect().DateAdd("second", "60", "SYSUTCDATETIME()")},LeaseToken=NULL,LeaseUntil=NULL,Attempts=0,LastCode=NULL
            WHERE TicketId=@TicketId AND Target=@Target AND LeaseToken=@LeaseToken AND Generation=@Generation AND LeaseUntil>SYSUTCDATETIME()
            """,
            new { lease.TicketId, lease.Target, lease.LeaseToken, lease.Generation, deadline }, ct, tx));
        if (updated != 1)
            throw new SupportOperationException(409, "sla_lease_lost");
    }

    private static async Task<Dictionary<string, DateTimeOffset>> ReadDeadlinesAsync(DbConnection connection, DbTransaction tx, EscalationTicket ticket, CancellationToken ct)
    {
        var policies = (await connection.QueryAsync<SupportTicketSlaPolicy>(Command(
                "SELECT Priority,FirstResponseMinutes,ResolutionMinutes FROM dbo.SupportTicketSlaPolicies WHERE ProductId=@ProductId AND IsActive=1",
                new { ticket.ProductId }, ct, tx)))
            .ToDictionary(policy => policy.Priority.Trim().ToLowerInvariant());
        var sla = TicketSlaCalculator.Calculate(ticket.CreatedAt, null, ticket.Status, ticket.Priority, ticket.OperationalResponseAt, policies);
        // Ticket timestamps are stored as Turkey local time.
        return new()
        {
            [FirstResponseTarget] = TurkeyTime.ToOffset(sla.firstResponseDueAt),
            [ResolutionTarget] = TurkeyTime.ToOffset(sla.resolutionDueAt)
        };
    }

    private sealed class EscalationTicket
    {
        public int Id { get; set; }
        public int ProductId { get; set; }
        public string Status { get; set; } = "";
        public string Priority { get; set; } = "";
        public int? AssignedUserId { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? OperationalResponseAt { get; set; }
        public bool Enabled { get; set; }
        public int? WarningMinutes { get; set; }
        public int? EscalationMinutes { get; set; }
        public bool NotifyAssignee { get; set; }
        public string RecipientUserIds { get; set; } = "[]";
        public long Version { get; set; }
    }

    private sealed record Lease(int TicketId, string Target, Guid LeaseToken, long Generation, int Attempts);
}
