using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Application.Tasks;

public interface ITaskMetadataService
{
    Task<OperationResult<TaskAssignableResponseResult>> GetAssignableAssigneesAsync(int productId, int userId);
}

public sealed class TaskAssignableResponseResult
{
    public List<TaskAssignableUserResult> Users { get; set; } = new();
}

public sealed class TaskAssignableUserResult
{
    public int UserId { get; set; }
    public int PrincipalId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string? AvatarUrl { get; set; }
    public string? ProfileImageUrl { get; set; }
    public string? Role { get; set; }
}
