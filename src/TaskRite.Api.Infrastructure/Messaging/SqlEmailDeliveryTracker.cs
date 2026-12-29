using System.Data.Common;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Messaging;

/// <summary>One row for each verification or invitation email: it limits repeated requests and shows whether the last one was sent.</summary>
public sealed class SqlEmailDeliveryTracker(IConfiguration configuration) : IEmailDeliveryTracker
{
    private static readonly TimeSpan EntityLockTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RequestWindow = TimeSpan.FromMinutes(15);

    private DbConnection Connection() => TaskRiteDatabase.From(configuration).CreateConnection();

    /// <summary>Null when the email was requested too often or is being sent right now.</summary>
    public async Task<Guid?> BeginAsync(string kind, int entityId, CancellationToken cancellationToken = default)
    {
        if (kind is not "verification" and not "invitation" || entityId <= 0)
            throw new ArgumentException("Unknown delivery entity.");

        await using var connection = Connection();
        await connection.OpenAsync(cancellationToken);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken);
        if (!await tx.LockAsync($"TaskRite:Email:{kind}:{entityId}", EntityLockTimeout, cancellationToken))
            throw new InvalidOperationException("Email request is busy.");

        var previous = await FindAsync(connection, kind, entityId, tx, cancellationToken);
        var now = DateTime.UtcNow;
        if (previous != null && previous.BlocksNewRequest(now))
        {
            await tx.RollbackAsync(cancellationToken);
            return null;
        }

        var attempt = Guid.NewGuid();
        // The lock above keeps this decision valid: nobody else adds the row of this email.
        await connection.ExecuteAsync(new CommandDefinition(previous != null
            ? """
              UPDATE dbo.EmailDeliveryAttempts SET AttemptId=@attempt,State='pending',
                RequestCount=CASE WHEN WindowStartedAtUtc<@windowStart THEN 1 ELSE RequestCount+1 END,
                WindowStartedAtUtc=CASE WHEN WindowStartedAtUtc<@windowStart THEN @now ELSE WindowStartedAtUtc END,
                LastRequestedAtUtc=@now,LeaseUntilUtc=NULL,UpdatedAtUtc=@now WHERE Kind=@kind AND EntityId=@entityId
              """
            : """
              INSERT INTO dbo.EmailDeliveryAttempts(Kind,EntityId,AttemptId,State,WindowStartedAtUtc,RequestCount,LastRequestedAtUtc,UpdatedAtUtc)
              VALUES(@kind,@entityId,@attempt,'pending',@now,1,@now,@now)
              """, new { kind, entityId, attempt, now, windowStart = now - RequestWindow }, tx, cancellationToken: cancellationToken));
        await tx.CommitAsync(cancellationToken);
        return attempt;
    }

    public async Task<string> StatusAsync(string kind, int entityId, CancellationToken cancellationToken = default)
    {
        await using var connection = Connection();
        return await connection.ExecuteScalarAsync<string>(new CommandDefinition(
            "SELECT State FROM dbo.EmailDeliveryAttempts WHERE Kind=@kind AND EntityId=@entityId",
            new { kind, entityId }, cancellationToken: cancellationToken)) ?? "pending";
    }

    public Task QueuedAsync(string kind, int entityId, Guid attempt, CancellationToken cancellationToken = default)
        => SetAsync(kind, entityId, attempt, "queued", cancellationToken);

    public Task FailedAsync(string kind, int entityId, Guid attempt, CancellationToken cancellationToken = default)
        => SetAsync(kind, entityId, attempt, "failed", cancellationToken);

    private async Task SetAsync(string kind, int entityId, Guid attempt, string state, CancellationToken cancellationToken)
    {
        await using var connection = Connection();
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.EmailDeliveryAttempts SET State=@state,UpdatedAtUtc=SYSUTCDATETIME(),LeaseUntilUtc=NULL
            WHERE Kind=@kind AND EntityId=@entityId AND AttemptId=@attempt AND State NOT IN ('sent','sending')
            """, new { kind, entityId, attempt, state }, cancellationToken: cancellationToken));
    }

    public async Task DeliverAsync(SendEmailMessage message, Func<Task> send, CancellationToken cancellationToken = default)
    {
        if (message.DeliveryAttemptId is not Guid attempt || message.DeliveryEntityId is not int entityId || message.DeliveryKind is not string kind)
        {
            await send();
            return;
        }

        await using var connection = Connection();
        var claimed = await connection.ExecuteAsync(new CommandDefinition($"""
            UPDATE dbo.EmailDeliveryAttempts SET State='sending',LeaseUntilUtc={connection.Dialect().DateAdd("minute", "5", "SYSUTCDATETIME()")},UpdatedAtUtc=SYSUTCDATETIME()
            WHERE Kind=@kind AND EntityId=@entityId AND AttemptId=@attempt AND State<>'sent'
              AND (State<>'sending' OR LeaseUntilUtc<SYSUTCDATETIME())
            """, new { kind, entityId, attempt }, cancellationToken: cancellationToken));
        if (claimed == 0)
        {
            var current = await FindAsync(connection, kind, entityId, null, cancellationToken);
            if (current == null || current.AttemptId != attempt || current.State == "sent")
                return;
            throw new InvalidOperationException("Tracked email delivery is in progress.");
        }

        // The outcome is stored even when the caller is cancelled: the email may already have left.
        await EmailDeliveryExecution.TrackAsync(send,
            accepted: () => connection.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.EmailDeliveryAttempts SET State='sent',LeaseUntilUtc=NULL,UpdatedAtUtc=SYSUTCDATETIME()
                WHERE Kind=@kind AND EntityId=@entityId AND AttemptId=@attempt
                """, new { kind, entityId, attempt }, cancellationToken: CancellationToken.None)),
            failed: () => connection.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.EmailDeliveryAttempts SET State='failed',LeaseUntilUtc=NULL,UpdatedAtUtc=SYSUTCDATETIME()
                WHERE Kind=@kind AND EntityId=@entityId AND AttemptId=@attempt AND State<>'sent'
                """, new { kind, entityId, attempt }, cancellationToken: CancellationToken.None)));
    }

    private static Task<Attempt?> FindAsync(DbConnection connection, string kind, int entityId, DbTransaction? tx, CancellationToken cancellationToken)
        => connection.QuerySingleOrDefaultAsync<Attempt>(new CommandDefinition(
            "SELECT * FROM dbo.EmailDeliveryAttempts WHERE Kind=@kind AND EntityId=@entityId",
            new { kind, entityId }, tx, cancellationToken: cancellationToken));

    private sealed class Attempt
    {
        private const int MaxRequestsPerWindow = 3;
        private static readonly TimeSpan RequestInterval = TimeSpan.FromMinutes(1);

        public Guid AttemptId { get; set; }
        public string State { get; set; } = string.Empty;
        public DateTime LastRequestedAtUtc { get; set; }
        public DateTime WindowStartedAtUtc { get; set; }
        public int RequestCount { get; set; }
        public DateTime? LeaseUntilUtc { get; set; }

        public bool BlocksNewRequest(DateTime now)
        {
            var requestedJustNow = LastRequestedAtUtc > now - RequestInterval;
            var windowIsFull = WindowStartedAtUtc > now - RequestWindow && RequestCount >= MaxRequestsPerWindow;
            var isBeingSent = State == "sending" && LeaseUntilUtc > now;
            return requestedJustNow || windowIsFull || isBeingSent;
        }
    }
}
