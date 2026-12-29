using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Infrastructure.Tasks;

public sealed partial class TaskCommandService : ITaskCommandService
{
    private readonly INotificationDispatcher? _notifications;
    private readonly TaskRiteDatabase _database;
    private readonly IConfiguration _configuration;
    private readonly IRealtimeNotifier _realtime;
    private readonly ILogger<TaskCommandService> _logger;

    public TaskCommandService(
        IConfiguration configuration,
        IRealtimeNotifier realtime,
        ILogger<TaskCommandService> logger, INotificationDispatcher? notifications = null)
    {
        _configuration = configuration;
        _database = TaskRiteDatabase.From(configuration);
        _realtime = realtime;
        _logger = logger;
        _notifications = notifications;
    }

    /// <summary>Checks that need no database. Null when the request may continue.</summary>
    private static OperationResult<T>? CheckRequiredFields<T>(string? title, int? productColumnId, int userId)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return OperationResult<T>.Validation("Title is required!");
        }

        if (!productColumnId.HasValue || productColumnId <= 0)
        {
            return OperationResult<T>.Validation("Status/column is required!");
        }

        if (userId == 0)
        {
            return OperationResult<T>.Unauthorized("Invalid token");
        }

        return null;
    }

    private static Task<int?> GetTaskProductIdAsync(DbConnection connection, int taskId)
    {
        return connection.QueryFirstOrDefaultAsync<int?>(
            "SELECT ProductId FROM Tasks WHERE Id = @Id AND IsDeleted = 0",
            new { Id = taskId });
    }
}
