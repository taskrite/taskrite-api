using System.Text.Json.Serialization;

namespace TaskRite.Api.Application.Todos.Models;

public class TodoResponseDto
{
    public int id { get; set; }
    public int userId { get; set; }
    public string title { get; set; } = null!;
    public string? description { get; set; }
    public string priority { get; set; } = null!;
    public string status { get; set; } = null!;
    public string? dueDate { get; set; }
    public string? tags { get; set; }
    public string? assignee { get; set; }
    public DateTime createdAt { get; set; }
    public DateTime? updatedAt { get; set; }
    public string? completedAt { get; set; }
    public int checklistTotal { get; set; }
    public int checklistCompleted { get; set; }
}

public class TodoItemDto
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("todoId")]
    public int TodoId { get; set; }

    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("isCompleted")]
    public bool IsCompleted { get; set; }

    [JsonPropertyName("createdAt")]
    public DateTime CreatedAt { get; set; }
}
