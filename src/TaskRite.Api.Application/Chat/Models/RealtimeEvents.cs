namespace TaskRite.Api.Application.Chat.Models;

public class UserTypingDto
{
    public int GroupId { get; set; }
    public string? Username { get; set; }
    public bool IsTyping { get; set; }
}
