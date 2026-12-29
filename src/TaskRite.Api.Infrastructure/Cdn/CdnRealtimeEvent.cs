using System.Text.Json.Serialization;
namespace TaskRite.Api.Infrastructure.Cdn;

public sealed record CdnRealtimeEvent(
    [property: JsonPropertyName("productId")] int ProductId,
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("module")] string? Module,
    [property: JsonPropertyName("entityId")] int? EntityId,
    [property: JsonPropertyName("originalName")] string? OriginalName = null,
    [property: JsonPropertyName("url")] string? Url = null,
    [property: JsonPropertyName("mimeType")] string? MimeType = null,
    [property: JsonPropertyName("fileSize")] long? FileSize = null,
    [property: JsonPropertyName("uploadDate")] string? UploadDate = null,
    [property: JsonPropertyName("uploaderName")] string? UploaderName = null);
