namespace TaskRite.StorageMigrator;

/// <summary>One stored file of the inventory. Error is the reason it cannot be migrated, or null.</summary>
internal sealed record Item(string Area, string EntityId, string Source, string Extension, long Size, string Sha256, string? Error);

/// <summary>The inventory file that the operator keeps between the steps of one run.</summary>
internal sealed record Manifest(Guid RunId, DateTime CreatedUtc, List<Item> Items);

/// <summary>A row of dbo.PrivateStorageMigration, the ledger of finished copies.</summary>
internal sealed class Receipt
{
    public string Area { get; set; } = "";
    public string EntityId { get; set; } = "";
    public string OriginalReference { get; set; } = "";
    public string NewReference { get; set; } = "";
    public string ContentSha256 { get; set; } = "";
    public long FileSize { get; set; }
    public DateTime? VerifiedAtUtc { get; set; }
    public DateTime? SwitchedAtUtc { get; set; }
    public DateTime? RolledBackAtUtc { get; set; }
}

/// <summary>Where the database keeps the file references of an area.</summary>
internal sealed record ReferenceColumn(string Table, string Id, string Ref)
{
    public static readonly Dictionary<string, ReferenceColumn> ByArea = new()
    {
        ["cdn"] = new("CDN_Files", "ID", "File_Path"),
        ["logos"] = new("Products", "ID", "ProductImageUrl"),
        ["avatars"] = new("User_Profiles", "User_ID", "AvatarUrl")
    };
}
