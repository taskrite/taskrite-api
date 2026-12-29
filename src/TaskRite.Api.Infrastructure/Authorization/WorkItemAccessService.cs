using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Authorization;

public sealed class WorkItemAccessService : IWorkItemAccessService
{
    private readonly TaskRiteDatabase _database;
    private readonly IProductAccessService _productAccessService;

    public WorkItemAccessService(IConfiguration configuration, IProductAccessService productAccessService)
    {
        _database = TaskRiteDatabase.From(configuration);
        _productAccessService = productAccessService;
    }

    public async Task<int?> GetChatGroupProductIdAsync(int groupId, CancellationToken cancellationToken = default)
    {
        const string sql = @"
            SELECT ProductId
            FROM dbo.ChatGroups
            WHERE Id = @GroupId
              AND IsActive = 1";

        return await ExecuteNullableIntAsync(sql, ("@GroupId", groupId), cancellationToken);
    }

    public async Task<int?> GetTaskProductIdAsync(int taskId, CancellationToken cancellationToken = default)
    {
        const string sql = @"
            SELECT ProductId
            FROM dbo.Tasks
            WHERE Id = @TaskId
              AND (IsDeleted = 0 OR IsDeleted IS NULL)";

        return await ExecuteNullableIntAsync(sql, ("@TaskId", taskId), cancellationToken);
    }

    public async Task<int?> GetSupportTicketProductIdAsync(int ticketId, CancellationToken cancellationToken = default)
    {
        const string sql = @"
            SELECT Product_ID
            FROM dbo.Support_Tickets
            WHERE ID = @TicketId
              AND (Is_Deleted = 0 OR Is_Deleted IS NULL)";

        return await ExecuteNullableIntAsync(sql, ("@TicketId", ticketId), cancellationToken);
    }

    public async Task<bool> CanAccessChatGroupAsync(int groupId, int userId, CancellationToken cancellationToken = default)
    {
        var productId = await GetChatGroupProductIdAsync(groupId, cancellationToken);
        if (!productId.HasValue)
        {
            return false;
        }

        if (!await _productAccessService.HasAccessAsync(productId.Value, userId, cancellationToken))
        {
            return false;
        }

        return await IsGroupMemberAsync(groupId, userId, cancellationToken);
    }

    public async Task<bool> CanAccessChatMessageAsync(int messageId, int userId, CancellationToken cancellationToken = default)
    {
        const string sql = @"
            SELECT m.GroupId
            FROM dbo.ChatMessages m
            WHERE m.Id = @MessageId";

        var groupId = await ExecuteNullableIntAsync(sql, ("@MessageId", messageId), cancellationToken);
        return groupId.HasValue && await CanAccessChatGroupAsync(groupId.Value, userId, cancellationToken);
    }

    public async Task<bool> CanAccessTaskAsync(int taskId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return (await TaskAccessPolicy.GetReadableTaskIdsAsync(connection, null, userId, new[] { taskId }, cancellationToken)).Contains(taskId);
    }

    public async Task<IReadOnlySet<int>> GetReadableTaskIdsAsync(int productId, int userId, IEnumerable<int> taskIds,
        CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await TaskAccessPolicy.GetReadableTaskIdsAsync(connection, productId, userId, taskIds, cancellationToken);
    }

    public async Task<bool> CanAccessSupportTicketAsync(int ticketId, int userId, CancellationToken cancellationToken = default)
    {
        var productId = await GetSupportTicketProductIdAsync(ticketId, cancellationToken);
        if (!productId.HasValue || !await _productAccessService.HasAccessAsync(productId.Value, userId, cancellationToken))
            return false;
        await using var connection = _database.CreateConnection();
        return await InteractiveTicketAuthorization.CanReadAsync(connection, productId.Value, ticketId, userId, cancellationToken);
    }

    public async Task<bool> CanAccessSupportTicketProductAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        if (!await _productAccessService.HasAccessAsync(productId, userId, cancellationToken))
        {
            return false;
        }

        const string sql = @"
            SELECT COUNT(1)
            FROM dbo.Department_Users du
            INNER JOIN dbo.Departments d ON d.ID = du.Department_ID
            WHERE du.User_ID = @UserId
              AND d.Product_ID = @ProductId
              AND (du.Is_Deleted = 0 OR du.Is_Deleted IS NULL)
              AND (d.Is_Deleted = 0 OR d.Is_Deleted IS NULL)";

        return await ExecuteCountExistsAsync(sql, cancellationToken, ("@ProductId", productId), ("@UserId", userId));
    }

    public async Task<bool> CanLinkSupportTicketToChatGroupAsync(int ticketId, int groupId, int userId, CancellationToken cancellationToken = default)
    {
        var ticketProductId = await GetSupportTicketProductIdAsync(ticketId, cancellationToken);
        var groupProductId = await GetChatGroupProductIdAsync(groupId, cancellationToken);

        if (!ticketProductId.HasValue || !groupProductId.HasValue || ticketProductId.Value != groupProductId.Value)
        {
            return false;
        }

        await using var department = _database.CreateConnection();
        return await InteractiveTicketAuthorization.CanUseDepartmentScopeAsync(department, ticketProductId.Value, ticketId, userId, cancellationToken)
            && await CanAccessChatGroupAsync(groupId, userId, cancellationToken);
    }

    private async Task<bool> IsGroupMemberAsync(int groupId, int userId, CancellationToken cancellationToken)
    {
        const string sql = @"
            SELECT COUNT(1)
            FROM dbo.ChatGroupMembers
            WHERE GroupId = @GroupId
              AND UserId = @UserId";

        return await ExecuteCountExistsAsync(sql, cancellationToken, ("@GroupId", groupId), ("@UserId", userId));
    }

    private async Task<int?> ExecuteNullableIntAsync(
        string sql,
        (string Name, object Value) parameter,
        CancellationToken cancellationToken)
    {
        await using var conn = _database.CreateConnection();
        await conn.OpenAsync(cancellationToken);

        await using var cmd = conn.CreateCommand(sql); // nosemgrep: csharp.lang.security.sqli.csharp-sqli.csharp-sqli
        cmd.AddParameter(parameter.Name, parameter.Value);

        var result = await cmd.ExecuteScalarAsync(cancellationToken);
        return result == null || result == DBNull.Value ? null : Convert.ToInt32(result);
    }

    private async Task<bool> ExecuteCountExistsAsync(
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object Value)[] parameters)
    {
        await using var conn = _database.CreateConnection();
        await conn.OpenAsync(cancellationToken);

        await using var cmd = conn.CreateCommand(sql); // nosemgrep: csharp.lang.security.sqli.csharp-sqli.csharp-sqli
        foreach (var parameter in parameters)
        {
            cmd.AddParameter(parameter.Name, parameter.Value);
        }

        return Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken)) > 0;
    }
}



