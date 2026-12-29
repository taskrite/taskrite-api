using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.TimeEntries.Models;

namespace TaskRite.Api.Application.TimeEntries;

public sealed class TimeEntryService : ITimeEntryService
{
    private readonly ICurrentUserService _currentUser;
    private readonly ITimeEntryRepository _repository;
    private readonly IWorkItemAccessService _workItems;

    public TimeEntryService(ICurrentUserService currentUser, ITimeEntryRepository repository, IWorkItemAccessService workItems)
    {
        _currentUser = currentUser;
        _repository = repository;
        _workItems = workItems;
    }

    public async Task<OperationResult<IReadOnlyCollection<TimeEntryDto>>> GetTimeEntriesAsync(int productId, string? startDate, string? endDate, int? taskId, int? userId, CancellationToken cancellationToken = default)
    {
        if (productId <= 0 || string.IsNullOrEmpty(startDate) || string.IsNullOrEmpty(endDate))
        {
            return OperationResult<IReadOnlyCollection<TimeEntryDto>>.Validation("productId, startDate, and endDate are required");
        }

        if (!DateTime.TryParse(startDate, out var start) || !DateTime.TryParse(endDate, out var end))
        {
            return OperationResult<IReadOnlyCollection<TimeEntryDto>>.Validation("Invalid date format");
        }

        var access = await ValidateProductAccessAsync(productId, cancellationToken, "You don't have access to this product");
        if (!access.Succeeded)
            return access.ToFailure<IReadOnlyCollection<TimeEntryDto>>();

        var normalizedUserId = userId.HasValue && userId.Value > 0 ? userId : null;
        var items = await _repository.GetTimeEntriesAsync(productId, start.Date, end.Date.AddDays(1).AddSeconds(-1), taskId, normalizedUserId, cancellationToken);
        return OperationResult<IReadOnlyCollection<TimeEntryDto>>.Success(items);
    }

    public async Task<OperationResult<CreateTimeEntryResponseDto>> CreateTimeEntryAsync(CreateTimeEntryDto dto, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<CreateTimeEntryResponseDto>.Unauthorized();

        if (dto.ProductId <= 0)
            return OperationResult<CreateTimeEntryResponseDto>.Validation("Invalid ProductId");
        var validation = TimeEntryValidation.Validate(dto.Task, dto.Category, dto.Hours, dto.Date, dto.StartTime, dto.EndTime, out var entryDate, out var startTime, out var endTime);
        if (validation != null)
            return OperationResult<CreateTimeEntryResponseDto>.Validation(validation);
        var access = await ValidateProductAccessAsync(dto.ProductId, cancellationToken, "You don't have access to this product");
        if (!access.Succeeded)
            return access.ToFailure<CreateTimeEntryResponseDto>();
        if (!await IsTaskInProductAsync(dto.TaskId, dto.ProductId, cancellationToken))
            return OperationResult<CreateTimeEntryResponseDto>.Validation("Task must belong to the selected product");

        var userId = _currentUser.UserId;
        var newId = await _repository.CreateTimeEntryAsync(new TimeEntryCreateData
        {
            ProductId = dto.ProductId,
            Project = dto.Project ?? "",
            Task = dto.Task!.Trim(),
            Category = dto.Category!.Trim(),
            Hours = (decimal)dto.Hours,
            Date = entryDate.Date,
            Notes = dto.Notes ?? "",
            Developer = await _repository.GetDeveloperFullNameAsync(userId, cancellationToken),
            DeveloperId = userId,
            StartTime = startTime,
            EndTime = endTime,
            CreatedBy = userId,
            TaskId = dto.TaskId
        }, cancellationToken);

        if (newId <= 0)
            return OperationResult<CreateTimeEntryResponseDto>.Forbidden();
        return OperationResult<CreateTimeEntryResponseDto>.Success(new CreateTimeEntryResponseDto
        {
            Success = true,
            Message = "Time entry created successfully",
            Id = newId
        });
    }

    public async Task<OperationResult<TimeEntrySuccessResponseDto>> UpdateTimeEntryAsync(int id, UpdateTimeEntryDto dto, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<TimeEntrySuccessResponseDto>.Unauthorized();
        if (id <= 0)
            return OperationResult<TimeEntrySuccessResponseDto>.Validation("Invalid ID");

        var validation = TimeEntryValidation.Validate(dto.Task, dto.Category, dto.Hours, dto.Date, dto.StartTime, dto.EndTime, out var entryDate, out var startTime, out var endTime);
        if (validation != null)
            return OperationResult<TimeEntrySuccessResponseDto>.Validation(validation);

        var ownershipAccess = await ValidateOwnershipAccessAsync(id, "You are not allowed to update this time entry", cancellationToken);
        if (!ownershipAccess.Succeeded)
            return ownershipAccess.ToFailure<TimeEntrySuccessResponseDto>();

        var ownership = await _repository.GetOwnershipAsync(id, cancellationToken);
        if (!await _repository.HasProductAccessAsync(ownership.ProductId, _currentUser.UserId, cancellationToken))
            return OperationResult<TimeEntrySuccessResponseDto>.Forbidden();
        if (!await IsTaskInProductAsync(dto.TaskId, ownership.ProductId, cancellationToken))
            return OperationResult<TimeEntrySuccessResponseDto>.Validation("Task must belong to the time entry product");

        var updated = await _repository.UpdateTimeEntryAsync(id, new TimeEntryUpdateData
        {
            Project = dto.Project ?? "",
            Task = dto.Task,
            Category = dto.Category,
            Hours = (decimal)dto.Hours,
            Date = entryDate.Date,
            Notes = dto.Notes ?? "",
            StartTime = startTime,
            EndTime = endTime,
            TaskId = dto.TaskId
        }, _currentUser.UserId, ownership.ProductId, cancellationToken);

        return updated
            ? Success("Time entry updated successfully")
            : OperationResult<TimeEntrySuccessResponseDto>.NotFound("Time entry not found");
    }

    public async Task<OperationResult<TimeEntrySuccessResponseDto>> DeleteTimeEntryAsync(int id, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<TimeEntrySuccessResponseDto>.Unauthorized();
        if (id <= 0)
            return OperationResult<TimeEntrySuccessResponseDto>.Validation("Invalid ID");

        var ownershipAccess = await ValidateOwnershipAccessAsync(id, "You are not allowed to delete this time entry", cancellationToken);
        if (!ownershipAccess.Succeeded)
            return ownershipAccess.ToFailure<TimeEntrySuccessResponseDto>();

        var ownership = await _repository.GetOwnershipAsync(id, cancellationToken);
        if (!await _repository.HasProductAccessAsync(ownership.ProductId, _currentUser.UserId, cancellationToken))
            return OperationResult<TimeEntrySuccessResponseDto>.Forbidden();
        var deleted = await _repository.DeleteTimeEntryAsync(id, _currentUser.UserId, ownership.ProductId, cancellationToken);
        return deleted
            ? Success("Time entry deleted successfully")
            : OperationResult<TimeEntrySuccessResponseDto>.NotFound("Time entry not found");
    }

    private async Task<OperationResult> ValidateOwnershipAccessAsync(int id, string forbiddenMessage, CancellationToken cancellationToken)
    {
        var ownership = await _repository.GetOwnershipAsync(id, cancellationToken);
        if (!ownership.Exists)
            return OperationResult.NotFound("Time entry not found");

        var access = await ValidateProductAccessAsync(ownership.ProductId, cancellationToken, "You don't have access to this product");
        if (!access.Succeeded)
            return access;

        return CanManageTimeEntry(_currentUser.UserId, ownership.DeveloperId, ownership.CreatedBy)
            ? OperationResult.Success()
            : OperationResult.Forbidden(forbiddenMessage);
    }

    private async Task<OperationResult> ValidateProductAccessAsync(int productId, CancellationToken cancellationToken, string forbiddenMessage)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult.Unauthorized();
        return await _repository.HasProductAccessAsync(productId, _currentUser.UserId, cancellationToken)
            ? OperationResult.Success()
            : OperationResult.Forbidden(forbiddenMessage);
    }

    private async Task<bool> IsTaskInProductAsync(int? taskId, int productId, CancellationToken cancellationToken)
        => taskId == null || (taskId > 0 && await _workItems.GetTaskProductIdAsync(taskId.Value, cancellationToken) == productId
            && await _workItems.CanAccessTaskAsync(taskId.Value, _currentUser.UserId, cancellationToken));

    private static bool CanManageTimeEntry(int currentUserId, int developerId, int createdBy)
    {
        return currentUserId == developerId || currentUserId == createdBy;
    }

    private static OperationResult<TimeEntrySuccessResponseDto> Success(string message)
    {
        return OperationResult<TimeEntrySuccessResponseDto>.Success(new TimeEntrySuccessResponseDto
        {
            Message = message,
            Success = true
        });
    }
}
