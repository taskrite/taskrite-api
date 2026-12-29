using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.TimeEntries.Models;

namespace TaskRite.Api.Application.TimeEntries;

public interface ITimeEntryService
{
    Task<OperationResult<IReadOnlyCollection<TimeEntryDto>>> GetTimeEntriesAsync(int productId, string? startDate, string? endDate, int? taskId, int? userId, CancellationToken cancellationToken = default);
    Task<OperationResult<CreateTimeEntryResponseDto>> CreateTimeEntryAsync(CreateTimeEntryDto dto, CancellationToken cancellationToken = default);
    Task<OperationResult<TimeEntrySuccessResponseDto>> UpdateTimeEntryAsync(int id, UpdateTimeEntryDto dto, CancellationToken cancellationToken = default);
    Task<OperationResult<TimeEntrySuccessResponseDto>> DeleteTimeEntryAsync(int id, CancellationToken cancellationToken = default);
}


