using Microsoft.Extensions.Diagnostics.HealthChecks;
using TaskRite.Api.Infrastructure.Chat;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Tasks;

namespace TaskRite.Api.HealthChecks;

/// <summary>Reports an optional feature that is switched on while the database is not prepared for it.</summary>
public sealed class OptionalFeatureReadinessCheck(IConfiguration configuration) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var problem = await FindTaskConcurrencyProblemAsync(cancellationToken) ?? await FindDurableChatProblemAsync(cancellationToken);
        return problem is null
            ? HealthCheckResult.Healthy("Every enabled optional feature is ready.")
            : HealthCheckResult.Unhealthy(problem);
    }

    private async Task<string?> FindTaskConcurrencyProblemAsync(CancellationToken cancellationToken)
    {
        try
        {
            var recoveryEnabled = TaskBranchRecovery.Enabled(configuration);
            if (!TaskConcurrency.Enabled(configuration))
                return recoveryEnabled ? "task-branch-recovery-requires-cas" : null;

            await using var connection = TaskRiteDatabase.From(configuration).CreateConnection();
            await connection.OpenAsync(cancellationToken);
            if (!await TaskConcurrency.CheckSchemaAsync(connection, cancellationToken))
                return "task-global-concurrency-schema-unavailable";
            if (!await TaskBranchSchema.IsOperationTableReadyAsync(connection))
                return "task-branch-workflow-schema-unavailable";
            if (recoveryEnabled && !await TaskBranchSchema.AreRecoveryTablesReadyAsync(connection))
                return "task-branch-recovery-schema-unavailable";
            return TaskConcurrency.AllWritersAdopted ? null : "task-global-concurrency-writer-coverage-incomplete";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch { return "task-global-concurrency-unavailable"; }
    }

    private async Task<string?> FindDurableChatProblemAsync(CancellationToken cancellationToken)
    {
        if (!bool.TryParse(configuration["Chat:DurableMessages:Enabled"] ?? "false", out var enabled))
            return "chat-durable-configuration-invalid";
        if (!enabled)
            return null;
        try
        {
            await using var connection = TaskRiteDatabase.From(configuration).CreateConnection();
            await connection.OpenAsync(cancellationToken);
            return await DurableChatCapability.IsAvailableAsync(connection, cancellationToken) ? null : "chat-durable-schema-unavailable";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch { return "chat-durable-schema-unavailable"; }
    }
}
