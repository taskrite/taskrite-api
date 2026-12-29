using System.Data;
using System.Data.Common;
using System.Text.RegularExpressions;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Messaging.Contracts;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Messaging;

/// <summary>Builds notifications about a person's own work and decides who may receive them. It does not deliver them.</summary>
public static class PersonalWorkNotifications
{
    private const string AssignedKind = "task-assigned";
    private const string UnassignedKind = "task-unassigned";
    private const string TicketReplyKind = "ticket-reply";

    /// <summary>The previous and the next assignee, unless they made the change themselves. Kind is the icon and the event type.</summary>
    public static IReadOnlyList<(int UserId, string Kind)> AssignmentRecipients(int actorId, int? previous, int? next)
    {
        if (previous == next)
            return Array.Empty<(int, string)>();

        var recipients = new List<(int, string)>();
        if (previous > 0 && previous != actorId)
            recipients.Add((previous.Value, UnassignedKind));
        if (next > 0 && next != actorId)
            recipients.Add((next.Value, AssignedKind));
        return recipients;
    }

    public static string TaskUrl(int productId, int taskId) => $"/crm/products/{productId}/tasks/{taskId}";

    internal static CreateNotificationMessage AssignmentMessage(int productId, int taskId, (int UserId, string Kind) recipient, string content) => new()
    {
        UserIds = new[] { recipient.UserId },
        Icon = recipient.Kind,
        Title = recipient.Kind == AssignedKind ? "Task assigned to you" : "Task assignment removed",
        Content = content,
        Category = "notification",
        ActionUrl = TaskUrl(productId, taskId)
    };

    public const string LegacyAssignmentContent = "Your task assignment has changed.";

    // The notification names the task (read from the database after commit, never from the client) so people can
    // tell several assignment notifications apart. Without a title the previous generic text is kept.
    public static string AssignmentContent(string? title)
    {
        var trimmed = (title ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            return LegacyAssignmentContent;
        return trimmed.Length <= 200 ? trimmed : trimmed[..199] + "…";
    }

    public static bool IsPersonalKind(string? icon) => icon is AssignedKind or UnassignedKind or TicketReplyKind;

    /// <summary>Whether the user may still see what the notification is about, at the moment of delivery.</summary>
    public static async Task<bool> CanDeliverAsync(DbConnection connection, int userId, string? icon, string? actionUrl, DbTransaction? transaction = null)
    {
        if (NotificationRecipientAccess.RequiresProduct(icon, actionUrl))
        {
            if (NotificationRecipientAccess.ProductId(actionUrl) is not int productId)
                return false;
            if (transaction is null)
                return await CanDeliverInOwnTransactionAsync(connection, userId, icon, actionUrl);
            if (!await NotificationRecipientAccess.AllowedAsync(connection, transaction, productId, userId, default))
                return false;
        }

        if (!IsPersonalKind(icon))
            return true;
        if (string.IsNullOrWhiteSpace(actionUrl))
            return false;
        return icon == TicketReplyKind
            ? await OwnsTicketAsync(connection, userId, actionUrl, transaction)
            : await AssignmentStillHoldsAsync(connection, userId, icon, actionUrl, transaction);
    }

    // Some callers have no transaction, but the access check needs one that keeps its answer valid.
    private static async Task<bool> CanDeliverInOwnTransactionAsync(DbConnection connection, int userId, string? icon, string? actionUrl)
    {
        var opened = connection.State != ConnectionState.Open;
        if (opened)
            await connection.OpenAsync();
        try
        {
            await using var transaction = await connection.BeginLockingTransactionAsync();
            var allowed = await CanDeliverAsync(connection, userId, icon, actionUrl, transaction);
            await transaction.CommitAsync();
            return allowed;
        }
        finally
        {
            if (opened)
                await connection.CloseAsync();
        }
    }

    private static async Task<bool> OwnsTicketAsync(DbConnection connection, int userId, string actionUrl, DbTransaction? transaction)
    {
        var match = Regex.Match(actionUrl, @"^/crm/support-tickets/(\d+)\?productId=(\d+)$");
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out var entityId) || !int.TryParse(match.Groups[2].Value, out var productId))
            return false;
        if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId, userId, default, transaction))
            return false;

        return await connection.ExecuteScalarAsync<bool>($@"
            SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.Support_Tickets_Interactive
            WHERE ID=@entityId AND Product_ID=@productId AND Created_By=@userId AND Is_Deleted=0{connection.Dialect().ForShare()}) THEN 1 ELSE 0 END AS bit)",
            new { entityId, productId, userId }, transaction);
    }

    private static async Task<bool> AssignmentStillHoldsAsync(DbConnection connection, int userId, string? icon, string actionUrl, DbTransaction? transaction)
    {
        var match = Regex.Match(actionUrl, @"^/crm/products/(\d+)/tasks/(\d+)$");
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out var productId) || !int.TryParse(match.Groups[2].Value, out var entityId))
            return false;
        if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId, userId, default, transaction))
            return false;

        return await connection.ExecuteScalarAsync<bool>($@"
            SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM (
                SELECT CASE WHEN p.Principal_Type='AGENT' THEN NULL ELSE COALESCE(p.User_ID,t.AssigneeId) END AS HumanId
                FROM Tasks t
                LEFT JOIN Principals p ON p.ID=t.AssigneePrincipalId
                WHERE t.Id=@entityId AND t.ProductId=@productId AND t.IsDeleted=0{connection.Dialect().ForShare("t")}) a
            WHERE (@icon='task-assigned' AND a.HumanId=@userId)
            OR (@icon='task-unassigned' AND (a.HumanId IS NULL OR a.HumanId<>@userId))) THEN 1 ELSE 0 END AS bit)",
            new { entityId, productId, userId, icon }, transaction);
    }

    public static async Task AssignmentCommittedAsync(DbConnection connection, INotificationDispatcher? dispatcher,
        ILogger logger, int productId, int taskId, int actorId, int? previous, int? next)
    {
        if (dispatcher == null)
            return;
        try
        {
            // Re-read current scope after commit. Never trust a client title, recipient or product URL.
            var current = await connection.QuerySingleOrDefaultAsync<AssignedTaskRow>(
                "SELECT ProductId, Title FROM Tasks WHERE Id=@taskId AND IsDeleted=0", new { taskId });
            if (current?.ProductId != productId)
                return;
            var content = AssignmentContent(current?.Title);
            foreach (var recipient in AssignmentRecipients(actorId, previous, next))
            {
                if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId, recipient.UserId))
                    continue;
                try
                {
                    await dispatcher.DispatchAsync(AssignmentMessage(productId, taskId, recipient, content));
                }
                catch (Exception ex)
                {
                    logger.LogWarning("FailureType={FailureType} Personal task notification dispatch failed for task {TaskId}.", FailureCode.Of(ex), taskId);
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning("FailureType={FailureType} Personal task notification eligibility failed for task {TaskId}.", FailureCode.Of(ex), taskId);
        }
    }

    private sealed class AssignedTaskRow
    {
        public int ProductId { get; set; }
        public string? Title { get; set; }
    }
}
