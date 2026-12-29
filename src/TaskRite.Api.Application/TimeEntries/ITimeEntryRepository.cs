using TaskRite.Api.Application.TimeEntries.Models;

namespace TaskRite.Api.Application.TimeEntries;

public interface ITimeEntryRepository
{
    Task<bool> HasProductAccessAsync(int productId, int userId, CancellationToken cancellationToken = default);
    Task<TimeEntryOwnership> GetOwnershipAsync(int timeEntryId, CancellationToken cancellationToken = default);
    Task<string> GetDeveloperFullNameAsync(int userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<TimeEntryDto>> GetTimeEntriesAsync(int productId, DateTime startDate, DateTime endDate, int? taskId, int? userId, CancellationToken cancellationToken = default);
    Task<int> CreateTimeEntryAsync(TimeEntryCreateData data, CancellationToken cancellationToken = default);
    Task<bool> UpdateTimeEntryAsync(int id, TimeEntryUpdateData data, int actorUserId, int productId, CancellationToken cancellationToken = default);
    Task<bool> DeleteTimeEntryAsync(int id, int actorUserId, int productId, CancellationToken cancellationToken = default);
}


