using System.Data.Common;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Calendar;
using TaskRite.Api.Application.Calendar.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Calendar;

/// <summary>
/// Hands due deliveries to one worker at a time. A claim is a lease: every later step must still own it, and every step
/// checks again that the recipient may see the event.
/// </summary>
public sealed class CalendarReminderRepository : ICalendarReminderRepository
{
    private readonly TaskRiteDatabase _database;
    private readonly int _leaseSeconds;
    private readonly int _maxAttempts;

    public CalendarReminderRepository(IConfiguration config)
    {
        _database = TaskRiteDatabase.From(config);
        _leaseSeconds = Math.Clamp(config.GetValue("CalendarReminders:LeaseSeconds", 120), 60, 900);
        _maxAttempts = Math.Clamp(config.GetValue("CalendarReminders:MaxRetryCount", 5), 1, 20);
    }

    private const string RecipientSql = @"
        SELECT d.Id,d.CalendarEventId,e.ProductId,d.UserId,d.DeliveryType,u.Mail AS RecipientEmail,
            COALESCE(NULLIF(LTRIM(RTRIM(CONCAT(up.Name,' ',up.Surname))),''),u.Username) AS RecipientName,e.Title,e.StartDateTime,e.AllDay,e.Location,e.MeetingUrl,d.ReminderMinutes,
            d.ReminderAtUtc,d.RetryCount,d.NotificationSentAtUtc,d.EmailSentAtUtc,
            c.ClaimId,c.NotificationMessageId,c.EmailMessageId
        FROM dbo.CalendarEventReminderDeliveries d
        JOIN dbo.CalendarEvents e ON e.Id=d.CalendarEventId
        JOIN dbo.Users u ON u.ID=d.UserId
        LEFT JOIN dbo.User_Profiles up ON up.User_ID=u.ID
        LEFT JOIN dbo.CalendarReminderClaimsV1 c ON c.DeliveryId=d.Id
        WHERE d.Id=@id AND d.IsDeleted=0 AND d.Status IN ('Pending','Processing','Sent') AND e.IsDeleted=0
          AND ISNULL(e.Status,'Planned') NOT IN ('Cancelled','Done')
          AND u.Is_Active=1 AND ISNULL(u.Is_Delete,0)=0
          AND (e.OwnerUserId=d.UserId OR EXISTS (
              SELECT 1 FROM dbo.CalendarEventParticipants ep
              WHERE ep.CalendarEventId=e.Id AND ep.UserId=d.UserId AND ep.IsDeleted=0))";

    public async Task<CalendarReminderDeliveryDto?> GetAuthorizedRecipientAsync(long deliveryId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        return await ReadAuthorizedAsync(connection, null, deliveryId, cancellationToken);
    }

    public async Task<IReadOnlyCollection<CalendarReminderDeliveryDto>> ClaimDueDeliveriesAsync(DateTime nowUtc, int batchSize, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken);
        // Serializes only the bounded claim selection, not delivery I/O.
        if (!await tx.LockAsync("calendar-reminder-claim-v1", TimeSpan.FromSeconds(1), cancellationToken))
            throw new TimeoutException("Calendar reminder claim lock unavailable.");
        var d = connection.Dialect();
        var candidates = await connection.QueryAsync<Candidate>(new CommandDefinition($@"
            SELECT {d.Top("@batch")} d.Id,d.Status,d.RetryCount,c.ClaimId,c.EmailDispatchState
            FROM dbo.CalendarEventReminderDeliveries d{d.Hint("UPDLOCK,READPAST,ROWLOCK")}
            LEFT JOIN dbo.CalendarReminderClaimsV1 c ON c.DeliveryId=d.Id
            WHERE d.IsDeleted=0 AND (
                d.Status='Pending' AND d.ReminderAtUtc<=SYSUTCDATETIME() AND (c.NextAttemptAtUtc IS NULL OR c.NextAttemptAtUtc<=SYSUTCDATETIME())
                OR d.Status='Processing' AND (c.LeaseUntilUtc IS NULL OR c.LeaseUntilUtc<=SYSUTCDATETIME()))
            ORDER BY d.ReminderAtUtc,d.Id{d.Limit("@batch")}{d.ForUpdateSkipLocked("d")}", new { batch = Math.Clamp(batchSize, 1, 500) }, tx, cancellationToken: cancellationToken));

        var claimed = new List<CalendarReminderDeliveryDto>();
        foreach (var candidate in candidates)
        {
            // The delivery is locked now. Its worker may have renewed the lease just before that.
            if (await connection.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM dbo.CalendarReminderClaimsV1 WHERE DeliveryId=@Id AND LeaseUntilUtc>SYSUTCDATETIME()",
                new { candidate.Id }, tx, cancellationToken: cancellationToken)) > 0)
                continue;

            var isAuthorized = await ReadAuthorizedAsync(connection, tx, candidate.Id, cancellationToken) is not null;
            if (FinalFailureOf(candidate, isAuthorized) is { } reason)
            {
                await GiveUpAsync(connection, tx, candidate.Id, reason, cancellationToken);
                continue;
            }

            await connection.ExecuteAsync(new CommandDefinition($@"
                INSERT INTO dbo.CalendarReminderClaimsV1(DeliveryId) SELECT @id WHERE NOT EXISTS(SELECT 1 FROM dbo.CalendarReminderClaimsV1 WHERE DeliveryId=@id);
                UPDATE dbo.CalendarReminderClaimsV1 SET ClaimId=@claim,LeaseUntilUtc={d.DateAdd("second", "@lease", "SYSUTCDATETIME()")},NextAttemptAtUtc=NULL WHERE DeliveryId=@id;
                UPDATE dbo.CalendarEventReminderDeliveries SET Status='Processing',RetryCount=RetryCount+1,LastError=NULL,UpdatedAtUtc=SYSUTCDATETIME() WHERE Id=@id;",
                new { id = candidate.Id, claim = Guid.NewGuid(), lease = _leaseSeconds }, tx, cancellationToken: cancellationToken));
            // Read again: the claim and message ids exist only now. A recipient who lost access since then is given up
            // when the lease ends.
            if (await ReadAuthorizedAsync(connection, tx, candidate.Id, cancellationToken) is { } delivery)
                claimed.Add(delivery);
        }
        await tx.CommitAsync(cancellationToken);
        return claimed;
    }

    public async Task<bool> RenewAndAuthorizeAsync(long deliveryId, Guid claimId, CancellationToken cancellationToken = default)
    {
        var allowed = false;
        await UpdateClaimedAsync(deliveryId, claimId, async (connection, tx) =>
        {
            allowed = await ReadAuthorizedAsync(connection, tx, deliveryId, cancellationToken) is not null;
            await connection.ExecuteAsync(new CommandDefinition(allowed
                ? $"UPDATE dbo.CalendarReminderClaimsV1 SET LeaseUntilUtc={connection.Dialect().DateAdd("second", "@lease", "SYSUTCDATETIME()")} WHERE DeliveryId=@id"
                : @"UPDATE dbo.CalendarEventReminderDeliveries SET Status='Failed',LastError='authorization-revoked',UpdatedAtUtc=SYSUTCDATETIME() WHERE Id=@id;
                    UPDATE dbo.CalendarReminderClaimsV1 SET ClaimId=NULL,LeaseUntilUtc=NULL WHERE DeliveryId=@id;",
                new { id = deliveryId, lease = _leaseSeconds }, tx, cancellationToken: cancellationToken));
        }, cancellationToken);
        return allowed;
    }

    public Task MarkNotificationSentAsync(long deliveryId, Guid claimId, CancellationToken cancellationToken = default)
        => UpdateClaimedAsync(deliveryId, claimId,
            "UPDATE dbo.CalendarEventReminderDeliveries SET NotificationSentAtUtc=COALESCE(NotificationSentAtUtc,SYSUTCDATETIME()),UpdatedAtUtc=SYSUTCDATETIME() WHERE Id=@id",
            new { id = deliveryId }, cancellationToken);

    public Task MarkEmailStartedAsync(long deliveryId, Guid claimId, CancellationToken cancellationToken = default)
        => UpdateClaimedAsync(deliveryId, claimId, async (connection, tx) =>
        {
            if (await ReadAuthorizedAsync(connection, tx, deliveryId, cancellationToken) is null)
                throw new CalendarReminderRecipientRevokedException();
            await connection.ExecuteAsync(new CommandDefinition("UPDATE dbo.CalendarReminderClaimsV1 SET EmailDispatchState='Started' WHERE DeliveryId=@id", new { id = deliveryId }, tx, cancellationToken: cancellationToken));
        }, cancellationToken);

    public Task MarkEmailSentAsync(long deliveryId, Guid claimId, CancellationToken cancellationToken = default)
        => UpdateClaimedAsync(deliveryId, claimId, @"
            UPDATE dbo.CalendarEventReminderDeliveries SET EmailSentAtUtc=COALESCE(EmailSentAtUtc,SYSUTCDATETIME()),UpdatedAtUtc=SYSUTCDATETIME() WHERE Id=@id;
            UPDATE dbo.CalendarReminderClaimsV1 SET EmailDispatchState='Sent' WHERE DeliveryId=@id;",
            new { id = deliveryId }, cancellationToken);

    public Task MarkSentAsync(long deliveryId, Guid claimId, CancellationToken cancellationToken = default)
        => UpdateClaimedAsync(deliveryId, claimId, @"
            UPDATE dbo.CalendarEventReminderDeliveries SET Status='Sent',SentAtUtc=SYSUTCDATETIME(),UpdatedAtUtc=SYSUTCDATETIME(),LastError=NULL WHERE Id=@id;
            UPDATE dbo.CalendarReminderClaimsV1 SET ClaimId=NULL,LeaseUntilUtc=NULL WHERE DeliveryId=@id;",
            new { id = deliveryId }, cancellationToken);

    // An e-mail that was started but not confirmed may have been delivered, so it is never retried.
    public Task MarkFailedAsync(long deliveryId, Guid claimId, string error, int maxRetryCount, CancellationToken cancellationToken = default)
        => UpdateClaimedAsync(deliveryId, claimId, async (connection, tx) =>
        {
            var state = await connection.QuerySingleAsync<DispatchState>(new CommandDefinition(@"
                SELECT c.EmailDispatchState,d.RetryCount FROM dbo.CalendarEventReminderDeliveries d
                JOIN dbo.CalendarReminderClaimsV1 c ON c.DeliveryId=d.Id WHERE d.Id=@id",
                new { id = deliveryId }, tx, cancellationToken: cancellationToken));
            var emailStarted = state.EmailDispatchState == "Started";
            var revoked = error == "authorization-revoked";
            await connection.ExecuteAsync(new CommandDefinition($@"
                UPDATE dbo.CalendarEventReminderDeliveries SET Status=@status,LastError=@lastError,UpdatedAtUtc=SYSUTCDATETIME() WHERE Id=@id;
                UPDATE dbo.CalendarReminderClaimsV1 SET ClaimId=NULL,LeaseUntilUtc=NULL,NextAttemptAtUtc={connection.Dialect().DateAdd("second", "@delay", "SYSUTCDATETIME()")},
                    EmailDispatchState=@emailState WHERE DeliveryId=@id;",
                new
                {
                    id = deliveryId,
                    status = revoked || emailStarted || state.RetryCount >= Math.Clamp(maxRetryCount, 1, 20) ? "Failed" : "Pending",
                    lastError = !revoked && emailStarted ? "email-delivery-unknown" : error[..Math.Min(error.Length, 1000)],
                    delay = state.RetryCount > 7 ? 900 : (1 << state.RetryCount) * 5,
                    emailState = emailStarted ? "Unknown" : state.EmailDispatchState
                }, tx, cancellationToken: cancellationToken));
        }, cancellationToken);

    private static async Task<CalendarReminderDeliveryDto?> ReadAuthorizedAsync(DbConnection connection, DbTransaction? tx, long deliveryId, CancellationToken ct)
    {
        var delivery = await connection.QueryFirstOrDefaultAsync<CalendarReminderDeliveryDto>(new CommandDefinition(RecipientSql, new { id = deliveryId }, tx, cancellationToken: ct));
        // Reuse Calendar/product eligibility, without adding task-specific role requirements.
        return delivery is not null && await ProductMembershipAccess.HasAccessAsync(connection, delivery.ProductId, delivery.UserId, ct, tx)
            ? delivery
            : null;
    }

    /// <summary>Why the delivery must not be tried again, or null when it may be claimed.</summary>
    private string? FinalFailureOf(Candidate candidate, bool isAuthorized)
    {
        if (!isAuthorized)
            return "authorization-revoked";
        // "Processing" means that an earlier worker lost its lease half way.
        if (candidate.Status == "Processing" && candidate.ClaimId is null)
            return "legacy-delivery-unknown";
        if (candidate.Status == "Processing" && candidate.EmailDispatchState == "Started")
            return "email-delivery-unknown";
        return candidate.RetryCount >= _maxAttempts ? "retry-limit" : null;
    }

    private static Task GiveUpAsync(DbConnection connection, DbTransaction tx, long deliveryId, string terminal, CancellationToken ct)
        => connection.ExecuteAsync(new CommandDefinition(@"UPDATE dbo.CalendarEventReminderDeliveries SET Status='Failed',LastError=@terminal,UpdatedAtUtc=SYSUTCDATETIME() WHERE Id=@id;
                    UPDATE dbo.CalendarReminderClaimsV1 SET ClaimId=NULL,LeaseUntilUtc=NULL,
                        EmailDispatchState=CASE WHEN EmailDispatchState='Started' THEN 'Unknown' ELSE EmailDispatchState END WHERE DeliveryId=@id;",
            new { id = deliveryId, terminal }, tx, cancellationToken: ct));

    private Task UpdateClaimedAsync(long deliveryId, Guid claimId, string sql, object parameters, CancellationToken ct)
        => UpdateClaimedAsync(deliveryId, claimId, (connection, tx) => connection.ExecuteAsync(new CommandDefinition(sql, parameters, tx, cancellationToken: ct)), ct);

    /// <summary>Runs the update only while the caller still owns the unexpired claim.</summary>
    private async Task UpdateClaimedAsync(long deliveryId, Guid claimId, Func<DbConnection, DbTransaction, Task> update, CancellationToken ct)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        // The delivery is locked before its claim, as in ClaimDueDeliveriesAsync.
        var dialect = connection.Dialect();
        var owned = await connection.ExecuteScalarAsync<long?>(new CommandDefinition($@"
            SELECT d.Id FROM dbo.CalendarEventReminderDeliveries d
            JOIN dbo.CalendarReminderClaimsV1 c{dialect.Hint("UPDLOCK,HOLDLOCK")}ON c.DeliveryId=d.Id
            WHERE d.Id=@id AND c.ClaimId=@claim AND c.LeaseUntilUtc>SYSUTCDATETIME() AND d.Status='Processing'{dialect.ForUpdate()}",
            new { id = deliveryId, claim = claimId }, tx, cancellationToken: ct));
        if (owned is null)
            throw new CalendarReminderClaimLostException();
        await update(connection, tx);
        await tx.CommitAsync(ct);
    }

    private sealed record DispatchState(string EmailDispatchState, int RetryCount);

    private sealed class Candidate
    {
        public long Id { get; set; }
        public string Status { get; set; } = "";
        public int RetryCount { get; set; }
        public Guid? ClaimId { get; set; }
        public string? EmailDispatchState { get; set; }
    }
}
