using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Application.Tasks;

public interface ITaskNoteService
{
    Task<OperationResult<TaskNoteResult>> GetNoteAsync(int taskId, int userId);

    Task<OperationResult<TaskNoteResult>> SaveNoteAsync(int taskId, int userId, SaveTaskNoteRequest request);
}

public sealed class TaskNoteResult
{
    public int? Id { get; set; }
    public int TaskId { get; set; }
    public string Note { get; set; } = string.Empty;
    public DateTime? CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}
