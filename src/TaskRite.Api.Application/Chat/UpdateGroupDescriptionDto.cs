namespace TaskRite.Api.Application.Chat;

/// <summary>Body of POST chat/conversations/{id}/description; empty clears it.</summary>
public sealed class UpdateGroupDescriptionDto
{
    public string? Description { get; set; }
}
