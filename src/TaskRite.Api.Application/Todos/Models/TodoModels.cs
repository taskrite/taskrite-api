namespace TaskRite.Api.Application.Todos.Models;

public sealed class TodoItemModel
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public string Priority { get; set; } = "medium";
    public string Status { get; set; } = "todo";
    public DateTime? DueDate { get; set; }
    public string? Tags { get; set; }
    public string? Assignee { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public int ChecklistTotal { get; set; }
    public int ChecklistCompleted { get; set; }
}

public sealed class CreateTodoRequestModel
{
    public string? Title { get; set; }
    public string? Description { get; set; }
    public string? Priority { get; set; }
    public string? Status { get; set; }
    public string? DueDate { get; set; }
    public string? Tags { get; set; }
}

public sealed class UpdateTodoRequestModel
{
    public string? Title { get; set; }
    public string? Description { get; set; }
    public string? Priority { get; set; }
    public string? Status { get; set; }
    public string? DueDate { get; set; }
    public string? Tags { get; set; }
}

public sealed class UpdateTodoContentRequestModel
{
    public string? Title { get; set; }
    public string? Description { get; set; }
}

public sealed class CreateTodoResult
{
    public int Id { get; set; }
    public string? Assignee { get; set; }
}

public sealed class TodoSubTaskModel
{
    public int Id { get; set; }
    public int TodoId { get; set; }
    public string Title { get; set; } = "";
    public bool IsCompleted { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class CreateSubTaskRequestModel
{
    public string? Title { get; set; }
}

public sealed class CreateSubTaskResult
{
    public int Id { get; set; }
}

public sealed class UpdateSubTaskRequestModel
{
    public bool IsCompleted { get; set; }
}

public sealed class TodoAssigneeProfile
{
    public int Id { get; set; }
    public string? Name { get; set; }
    public string? Surname { get; set; }
}

