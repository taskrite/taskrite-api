using System.Data.Common;
using Dapper;
using Microsoft.AspNetCore.SignalR;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Infrastructure.Tasks;

public sealed partial class TaskSprintCommandService : ITaskSprintCommandService
{
    private readonly TaskRiteDatabase _database;
    private readonly IConfiguration _planningConfiguration;
    private readonly ILogger<TaskSprintCommandService> _logger;
    private readonly IRealtimeNotifier _realtime;

    public TaskSprintCommandService(IConfiguration configuration, ILogger<TaskSprintCommandService> logger, IRealtimeNotifier realtime)
    {
        _planningConfiguration = configuration;
        _database = TaskRiteDatabase.From(configuration);
        _logger = logger;
        _realtime = realtime;
    }

    public async Task<OperationResult<CreateSprintResult>> CreateSprintAsync(CreateSprintRequest request, int userId)
    {
        if (userId <= 0)
            return OperationResult<CreateSprintResult>.Unauthorized("Invalid token");
        if (request.ProductId <= 0 || string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 200 ||
            request.StartDate?.Date > request.EndDate?.Date || request.CapacityPoints < 0 || request.DurationWeeks < 0)
            return OperationResult<CreateSprintResult>.Validation("Invalid sprint details");

        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();
            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, request.ProductId, userId) ||
                !await TaskWriteAuthorization.CanManageSprintsAsync(connection, request.ProductId, userId))
                return OperationResult<CreateSprintResult>.Forbidden();

            // Date-only values are persisted as SQL DATE; no timezone conversion is applied.
            var sprintId = await connection.ExecuteScalarAsync<int>($@"
                INSERT INTO TaskSprints
                    (ProductId, Name, Goal, Status, StartDate, EndDate, CapacityPoints, CreatedAt, CreatedBy, IsDeleted)
                VALUES
                    (@ProductId, @Name, @Goal, 'planned', @StartDate, @EndDate, @CapacityPoints, {TurkeySqlTime.Now}, @UserId, 0){_database.Dialect.ReturnIdentity("Id")}",
                new
                {
                    request.ProductId,
                    Name = request.Name.Trim(),
                    request.Goal,
                    StartDate = request.StartDate?.Date,
                    EndDate = request.EndDate?.Date,
                    request.CapacityPoints,
                    UserId = userId
                });

            await PublishSprintEventAsync("SprintCreated", request.ProductId, sprintId);
            return OperationResult<CreateSprintResult>.Success(new CreateSprintResult { Id = sprintId, Message = "Sprint created" });
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to create sprint for product {ProductId}", FailureCode.Of(ex), request.ProductId);
            return OperationResult<CreateSprintResult>.Unexpected("Could not create the sprint");
        }
    }

    public async Task<OperationResult> ActivateSprintAsync(int sprintId, int userId)
    {
        if (userId <= 0)
            return OperationResult.Unauthorized("Invalid token");
        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();
            var sprint = await connection.QueryFirstOrDefaultAsync<SprintDto>(@"
                SELECT Id, ProductId, Status FROM TaskSprints WHERE Id = @Id AND IsDeleted = 0", new { Id = sprintId });
            if (sprint == null)
                return OperationResult.NotFound("Sprint not found");
            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, sprint.ProductId, userId) ||
                !await TaskWriteAuthorization.CanManageSprintsAsync(connection, sprint.ProductId, userId))
                return OperationResult.Forbidden();

            await using var dbTx = await connection.BeginTransactionAsync();
            var tx = dbTx;
            try
            {
                var conflict = await TryActivateAsync(connection, tx, sprint.ProductId, sprintId, userId);
                if (conflict is not null)
                {
                    await tx.RollbackAsync();
                    return conflict;
                }

                await SprintPlanningStore.CaptureCommitmentAsync(connection, tx, sprintId, InstallationTimeZone.From(_planningConfiguration));
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }

            await PublishSprintEventAsync("SprintActivated", sprint.ProductId, sprintId);
            return OperationResult.Success("Sprint activated");
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to activate sprint {SprintId}", FailureCode.Of(ex), sprintId);
            return OperationResult.Unexpected("Could not activate the sprint");
        }
    }

    /// <summary>Moves a planned sprint to active; returns the conflict that prevents it, or null when it is active.</summary>
    private static async Task<OperationResult?> TryActivateAsync(DbConnection connection, DbTransaction tx, int productId, int sprintId, int userId)
    {
        // Serialize all activations for this product, including different sprint rows.
        if (!await SprintPlanningStore.TryLockProductAsync(tx, productId))
            return OperationResult.Conflict("Could not acquire the sprint activation lock");

        var d = connection.Dialect();
        var status = await connection.QueryFirstOrDefaultAsync<string>($@"
            SELECT Status FROM TaskSprints{d.Hint("UPDLOCK,HOLDLOCK")}
            WHERE Id = @Id AND ProductId = @ProductId AND IsDeleted = 0{d.ForUpdate()}",
            new { Id = sprintId, ProductId = productId }, tx);
        if (!string.Equals(status, "planned", StringComparison.OrdinalIgnoreCase))
            return OperationResult.Conflict("Only a planned sprint can be activated", "sprint_not_planned");

        var activeSprints = await connection.ExecuteScalarAsync<int>(@"
            SELECT COUNT(1) FROM TaskSprints
            WHERE ProductId = @ProductId AND IsDeleted = 0 AND Status = 'active'",
            new { ProductId = productId }, tx);
        if (activeSprints != 0)
            return OperationResult.Conflict("This product already has an active sprint", "sprint_already_active");

        var updated = await connection.ExecuteAsync($@"
            UPDATE TaskSprints SET SprintRevision = SprintRevision + 1, Status = 'active', UpdatedAt = {TurkeySqlTime.Now}, UpdatedBy = @UserId
            WHERE Id = @Id AND ProductId = @ProductId AND IsDeleted = 0 AND Status = 'planned'",
            new { Id = sprintId, ProductId = productId, UserId = userId }, tx);
        return updated == 1 ? null : OperationResult.Conflict("The sprint status changed", "sprint_state_conflict");
    }

    private async Task PublishSprintEventAsync(string eventName, int productId, int sprintId)
    {
        try
        {
            await _realtime.Clients.Group(SignalRGroupNames.Product(productId))
                .SendAsync(eventName, new { SprintId = sprintId, ProductId = productId });
        }
        catch (Exception ex)
        {
            _logger.LogWarning("FailureType={FailureType} Failed to publish {EventName} for sprint {SprintId}", FailureCode.Of(ex), eventName, sprintId);
        }
    }

    /// <summary>Sends the events the caller has just committed. The outbox worker retries whatever fails here.</summary>
    private async Task TryDispatchPlanningEventsAsync()
    {
        try
        {
            await SprintEventOutbox.DrainAsync(_database, _realtime, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("FailureType={FailureType} Sprint event pending in outbox", FailureCode.Of(ex));
        }
    }

    private sealed class PlanningSprint
    {
        public int Id { get; set; }
        public int ProductId { get; set; }
        public string Name { get; set; } = "";
        public string Status { get; set; } = "";
        public DateTime? StartDate { get; set; }
        public DateTime? EndDate { get; set; }
        public long SprintRevision { get; set; }
    }
}
