using System.Text.Json.Serialization;

namespace TaskRite.Api.Application.CustomerTicketing.Attachments;

/// <summary>A file shared on a customer ticket. Only the opaque <see cref="Key"/> leaves the API.</summary>
public sealed class CustomerTicketAttachmentDto
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string MimeType { get; set; } = "";
    public long Size { get; set; }
    public bool IsInternal { get; set; }
    public string UploadedByType { get; set; } = "";
    public DateTime CreatedAt { get; set; }

    [JsonIgnore] public int Id { get; set; }
    [JsonIgnore] public int ProductId { get; set; }
    [JsonIgnore] public int CustomerId { get; set; }
    [JsonIgnore] public int? TicketId { get; set; }
    [JsonIgnore] public int? MessageId { get; set; }
    [JsonIgnore] public int CdnFileId { get; set; }
    [JsonIgnore] public int? UploadedByUserId { get; set; }
}

/// <summary>What the uploader may send right now; lets the UI reject oversized files before uploading.</summary>
public sealed class CustomerTicketAttachmentPolicyDto
{
    public long MaxFileBytes { get; set; }
    public long? RemainingStorageBytes { get; set; }
    public int MaxFilesPerMessage { get; set; }
    public IReadOnlyCollection<string> AllowedExtensions { get; set; } = Array.Empty<string>();
}

public sealed class CustomerTicketAttachmentUpload
{
    public Guid? UploadRequestId { get; set; }
    public string OriginalName { get; set; } = "";
    public string MimeType { get; set; } = "";
    public long FileSize { get; set; }
    public byte[] HeaderBytes { get; set; } = Array.Empty<byte>();
    public Func<Stream, CancellationToken, Task> WriteToStreamAsync { get; set; } = (_, _) => Task.CompletedTask;
}

public sealed class CustomerTicketAttachmentDownload
{
    public string Name { get; set; } = "";
    public string MimeType { get; set; } = "application/octet-stream";
    public Stream Content { get; set; } = Stream.Null;
}

/// <summary>Scope a set of pending uploads must match before they are bound to a new message.</summary>
public sealed record AttachmentLinkScope(int ProductId, int CustomerId, int TicketId, string UploadedByType, int? UploadedByUserId);
