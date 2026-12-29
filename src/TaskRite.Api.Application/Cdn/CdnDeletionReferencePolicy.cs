using System.Globalization;
using System.Text.RegularExpressions;

namespace TaskRite.Api.Application.Cdn;

/// <summary>Last check before an R2 object is deleted for good: the target must be exactly the file named by the job.</summary>
public static class CdnDeletionReferencePolicy
{
    private const int KeyPartCount = 5;
    private const string MigrationFolder = "migration";
    private static readonly Regex UploadedName = new(@"^[a-f0-9]{32}\.[a-z0-9]{1,8}$", RegexOptions.CultureInvariant);
    private static readonly Regex MigratedName = new(@"^[a-f0-9]{64}\.[a-z0-9]{1,8}$", RegexOptions.CultureInvariant);

    /// <summary>The object key to delete, or false when the job does not point to its own CDN file in the configured bucket.</summary>
    public static bool TryGetKey(CdnObjectDeletionJob job, string configuredBucket, out string key)
    {
        key = string.Empty;
        if (!HasIdentity(job) || !IsConfiguredBucket(job, configuredBucket))
            return false;
        if (string.IsNullOrWhiteSpace(job.ObjectReference) || !job.ObjectReference.StartsWith("r2:v1/cdn/", StringComparison.Ordinal))
            return false;

        var candidate = PrivateObjectKey.FromReference(job.ObjectReference);
        if (!PrivateObjectKey.IsValid(candidate) || !IsOwnFile(job, candidate.Split('/')))
            return false;

        key = candidate;
        return true;
    }

    private static bool HasIdentity(CdnObjectDeletionJob job)
        => job.JobId != Guid.Empty && job.FileId > 0 && job.ProductId > 0 && !string.IsNullOrWhiteSpace(job.Module);

    private static bool IsConfiguredBucket(CdnObjectDeletionJob job, string configuredBucket)
        => string.Equals(job.StorageProvider, "R2", StringComparison.Ordinal)
            && PrivateObjectKey.IsBucketName(job.BucketName)
            && string.Equals(job.BucketName, configuredBucket, StringComparison.Ordinal);

    /// <summary>Accepts <c>v1/cdn/{module}/{product}/{name}</c> and, for migrated files, <c>v1/cdn/migration/{file}/{name}</c>.</summary>
    private static bool IsOwnFile(CdnObjectDeletionJob job, string[] keyParts)
    {
        if (keyParts.Length != KeyPartCount)
            return false;

        var folder = keyParts[2];
        var owner = keyParts[3];
        var name = keyParts[4];
        if (folder == MigrationFolder)
            return owner == job.FileId.ToString(CultureInfo.InvariantCulture) && MigratedName.IsMatch(name);

        return CdnModules.All.Contains(folder, StringComparer.OrdinalIgnoreCase)
            && string.Equals(folder, job.Module, StringComparison.OrdinalIgnoreCase)
            && owner == job.ProductId.ToString(CultureInfo.InvariantCulture)
            && UploadedName.IsMatch(name);
    }
}
