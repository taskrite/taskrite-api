using System.Text.Json.Serialization;

namespace TaskRite.Api.Application.Cdn.Models;

public class Base64FileUploadRequestDto
{
    public string FileName { get; set; } = "";
    public string MimeType { get; set; } = "";
    public string Base64Data { get; set; } = "";
}

public class Base64AvatarUploadRequestDto
{
    public string FileName { get; set; } = "";
    public string MimeType { get; set; } = "";
    public string Base64Data { get; set; } = "";
}

public class CreateAttachmentResponseDto
{
    [JsonPropertyName("id")]
    public int Id { get; set; }
}
