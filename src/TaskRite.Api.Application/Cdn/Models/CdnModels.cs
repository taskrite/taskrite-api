namespace TaskRite.Api.Application.Cdn.Models;

public sealed class CdnUploadRequest
{
    public Guid? UploadRequestId { get; set; }
    public int ProductId { get; set; }
    public string Module { get; set; } = "general";
    public int? EntityId { get; set; }
    public string OriginalName { get; set; } = string.Empty;
    public string MimeType { get; set; } = string.Empty;
    public long FileSize { get; set; }
    public byte[] HeaderBytes { get; set; } = Array.Empty<byte>();
    public Func<Stream, CancellationToken, Task> WriteToStreamAsync { get; set; } = (_, _) => Task.CompletedTask;
}

public sealed class CdnStoredFile
{
    public Guid? UploadRequestId { get; set; }
    public int Id { get; set; }
    public int ProductId { get; set; }
    public int UploadedBy { get; set; }
    public string Module { get; set; } = string.Empty;
    public int? EntityId { get; set; }
    public string OriginalName { get; set; } = string.Empty;
    public string StoredName { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string MimeType { get; set; } = string.Empty;
    public long FileSize { get; set; }
}

public sealed class CdnDownloadResult
{
    public Stream? Content { get; set; }
    public string OriginalName { get; set; } = string.Empty;
    public string MimeType { get; set; } = string.Empty;
    public byte[] Bytes { get; set; } = Array.Empty<byte>();
}

public sealed class CdnFileUploadedNotification
{
    public FileUploadResponseDto File { get; set; } = new();
}

public sealed class CdnFileDeletedNotification
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public string Module { get; set; } = string.Empty;
    public int? EntityId { get; set; }
}

public sealed class FileUploadResponseDto
{
    public long Id { get; set; }
    public string OriginalName { get; set; } = string.Empty;
    public string Module { get; set; } = string.Empty;
    public int? EntityId { get; set; }
    public string Url { get; set; } = string.Empty;
    public string MimeType { get; set; } = string.Empty;
    public long FileSize { get; set; }
    public string UploadDate { get; set; } = string.Empty;
    public string UploaderName { get; set; } = string.Empty;
}

public sealed class FileItemDto
{
    public int id { get; set; }
    public string originalName { get; set; } = string.Empty;
    public string mimeType { get; set; } = string.Empty;
    public long fileSize { get; set; }
    public string uploadDate { get; set; } = string.Empty;
    public string uploaderName { get; set; } = string.Empty;
    public int uploadedBy { get; set; }
    public string module { get; set; } = string.Empty;
    public int? entityId { get; set; }
    public string url { get; set; } = string.Empty;
}

public sealed class CdnSuccessResponseDto
{
    public string Message { get; init; } = string.Empty;
    public bool Success { get; init; }
}
