using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Tasks;

namespace TaskRite.Api.Infrastructure.Messaging;

/// <summary>The outbox counterpart of <see cref="PersonalWorkNotifications"/>: it writes in the transaction of the task change.</summary>
public static class PersonalWorkOutbox
{
    /// <summary>False when the outbox is off: the caller then notifies directly, after its commit.</summary>
    public static async Task<bool> AssignmentAsync(
        IConfiguration configuration,
        DbConnection connection,
        DbTransaction transaction,
        int productId,
        int taskId,
        int actorId,
        int? previous,
        int? next,
        string? revision,
        CancellationToken ct = default)
    {
        if (!NotificationOutboxStore.Enabled(configuration))
            return false;
        // Supported task writers must use the existing global CAS contract. Never invent a retry key.
        if (!TaskConcurrency.Enabled(configuration) || string.IsNullOrWhiteSpace(revision))
            throw new NotificationOutboxUnavailableException();

        var accountId = await NotificationOutboxSql.RequireProductAccountAsync(connection, transaction, productId, ct);
        await NotificationOutboxSchema.RequireAsync(connection, transaction, ct);
        var title = await connection.ExecuteScalarAsync<string?>(NotificationOutboxSql.Command(
            "SELECT Title FROM dbo.Tasks WHERE Id=@taskId AND ProductId=@productId", new { taskId, productId }, transaction, ct));
        var content = PersonalWorkNotifications.AssignmentContent(title);

        foreach (var recipient in PersonalWorkNotifications.AssignmentRecipients(actorId, previous, next))
        {
            if (!await ProductMembershipAccess.HasAccessAsync(connection, productId, recipient.UserId, ct, transaction, accountId))
                continue;

            var scope = new NotificationOutboxScope(accountId, productId, recipient.Kind, taskId, $"revision:{revision}:recipient:{recipient.UserId}");
            var message = PersonalWorkNotifications.AssignmentMessage(productId, taskId, recipient, content);
            await NotificationOutboxStore.AppendAsync(connection, transaction, scope, message, ct);
        }

        return true;
    }

    public static async Task DeletedAuditAsync(
        IConfiguration configuration,
        DbConnection connection,
        DbTransaction transaction,
        int productId,
        int taskId,
        string? revision,
        CancellationToken ct = default)
    {
        if (!NotificationOutboxStore.Enabled(configuration))
            return;
        if (string.IsNullOrWhiteSpace(revision))
            throw new NotificationOutboxUnavailableException();

        var accountId = await NotificationOutboxSql.RequireProductAccountAsync(connection, transaction, productId, ct);
        // Existing delete has no notification audience. Capture the lifecycle intent without inventing one.
        var scope = new NotificationOutboxScope(accountId, productId, "task-deleted-audit", taskId, $"revision:{revision}");
        await NotificationOutboxStore.AppendAsync(connection, transaction, scope, new CreateNotificationMessage(), ct);
    }
}
