namespace TaskRite.Api.Application.Todos.Models;

// Request bodies. A non-nullable Title makes the framework reject a body without one.
public class CreateSubTaskRequest
{
    public string Title { get; set; } = "";
}

public class UpdateSubTodoTaskRequest
{
    public bool IsCompleted { get; set; }
}

public class CreateTodoRequest
{
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public string? Priority { get; set; }
    public string? Status { get; set; }
    public string? DueDate { get; set; }
    public string? Tags { get; set; }
}

public class UpdateTodoRequest
{
    public string? Title { get; set; }
    public string? Description { get; set; }
    public string? Priority { get; set; }
    public string? Status { get; set; }
    public string? DueDate { get; set; }
    public string? Tags { get; set; }
}

public class UpdateTodoContentRequest
{
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
}
