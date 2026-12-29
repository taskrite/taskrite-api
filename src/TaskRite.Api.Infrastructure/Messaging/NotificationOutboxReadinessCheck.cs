using System.Data.Common;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Common.Workers;

namespace TaskRite.Api.Infrastructure.Messaging;

public sealed class NotificationOutboxReadinessCheck(IConfiguration config, IServiceScopeFactory scopes, WorkerReadinessRegistry registry) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var producer = NotificationOutboxStore.Enabled(config);
            var dispatcher = NotificationOutboxStore.DispatcherEnabled(config);
            if (!producer && !dispatcher)
                return HealthCheckResult.Healthy("Notification outbox disabled; no durable guarantee advertised.");
            if (!producer || !dispatcher)
                return HealthCheckResult.Unhealthy("Outbox producer/dispatcher capability mismatch.");
            if (!NotificationOutboxContract.Flag(config["Tasks:GlobalConcurrency:Enabled"]) || !NotificationOutboxContract.Flag(config["Chat:DurableMessages:Enabled"]))
                return HealthCheckResult.Unhealthy("Outbox adopted producers require task CAS and keyed chat capabilities; legacy producers remain outside coverage.");
            using var scope = scopes.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<NotificationOutboxStore>();
            await using var connection = await store.OpenAsync(cancellationToken);
            await NotificationOutboxSchema.RequireAsync(connection, null, cancellationToken);
            if (registry.Status(NotificationOutboxWorker.Name) != "succeeded")
                return HealthCheckResult.Unhealthy("Outbox worker cycle is unobserved, failed, stopped or stale.");
            // Unresolved/quarantined events remain visible; health never calls publish or cleanup.
            if (await HasUnresolvedEventsAsync(connection, cancellationToken))
                return HealthCheckResult.Degraded("Outbox has unresolved events requiring review/recovery.");
            return HealthCheckResult.Healthy("Outbox adopted-path schema and recent cycle verified; transport handoff is at-least-once, not proof of recipient receipt.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch { return HealthCheckResult.Unhealthy("Outbox readiness unavailable."); }
    }

    private static async Task<bool> HasUnresolvedEventsAsync(DbConnection connection, CancellationToken cancellationToken)
        => await connection.ExecuteScalarAsync<bool>(NotificationOutboxSql.Command($@"
            SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.NotificationOutboxV1
            WHERE State=3 OR (State=1 AND LeaseUntil<SYSUTCDATETIME())
            OR (State=0 AND (AttemptCount>0 OR CreatedAt<{connection.Dialect().DateAdd("minute", "-5", "SYSUTCDATETIME()")}))) THEN 1 ELSE 0 END AS bit)", null, null, cancellationToken));
}
