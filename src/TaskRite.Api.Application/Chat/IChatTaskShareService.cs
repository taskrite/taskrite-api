using TaskRite.Api.Application.Chat.Models;

namespace TaskRite.Api.Application.Chat;

/// <summary>Finds a task to share and posts a reference to it in a conversation.</summary>
public interface IChatTaskShareService
{
    /// <summary>The latest tasks of the product, or every match when a search text is given.</summary>
    Task<ChatResult<List<TaskListItemDto>>> FindTasksAsync(ChatCaller caller, int productId, string search);
    Task<ChatResult<TaskDetailDto>> GetTaskAsync(ChatCaller caller, int taskId);
    Task<ChatResult<TaskResponseDto>> ShareAsync(ChatCaller caller, SendTaskMessageDto dto);
}
