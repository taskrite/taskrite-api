using System.Globalization;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Common.Workers;

namespace TaskRite.Api.Infrastructure.Cdn;

/// <summary>
/// Removes local files whose upload never got a row, or whose row has been in the trash for a month. Upload
/// transactions own the quota; this worker only reconciles physical files.
/// </summary>
public sealed class CdnUploadRecovery : BackgroundService
{
    /// <summary>Far longer than the two-minute upload budget, so copies in progress are never touched.</summary>
    private static readonly TimeSpan GracePeriod = TimeSpan.FromDays(1);

    /// <summary>Uploads are stored as 32 hexadecimal digits plus their extension.</summary>
    private const int GeneratedNameLength = 32;

    private readonly IConfiguration _configuration;
    private readonly WorkerReadinessRegistry? _readiness;
    private readonly IWorkerLeadership? _leadership;
    private readonly IWebHostEnvironment _environment;
    private readonly ILogger<CdnUploadRecovery> _logger;

    public CdnUploadRecovery(IConfiguration configuration, IWebHostEnvironment environment, ILogger<CdnUploadRecovery> logger, WorkerReadinessRegistry? readiness = null, IWorkerLeadership? leadership = null)
    {
        _configuration = configuration;
        _environment = environment;
        _logger = logger;
        _readiness = readiness;
        _leadership = leadership;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!DeploymentSettings.IsSaaS(_configuration))
            return;
        using var progress = _readiness?.Start(nameof(CdnUploadRecovery), TimeSpan.FromHours(2) + TimeSpan.FromSeconds(30));
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), _readiness?.Clock ?? TimeProvider.System);
        do
        {
            progress?.Begin();
            try
            {
                if (await _leadership.IsLeaderOrSoleAsync(nameof(CdnUploadRecovery), stoppingToken))
                    await ReconcileAsync(stoppingToken);
                progress?.Succeeded();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                progress?.Failed();
                _logger.LogWarning("CDN reconciliation failed. FailureType={FailureType}", FailureCode.Of(error));
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Deletes local uploads that no row refers to any more and returns how many were removed.</summary>
    public async Task<int> ReconcileAsync(CancellationToken cancellationToken = default)
    {
        var root = new FileStoragePaths(_configuration, _environment).CdnRoot;
        if (!Directory.Exists(root))
            return 0;

        var rows = await LoadReferencesAsync(cancellationToken);
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var retainedPaths = rows.Where(row => !row.Expired).Select(row => row.FilePath.Replace('\\', '/')).ToHashSet(comparer);
        // Preserve referenced names even when a historical row used a different path prefix.
        // A conservative false positive is safer than deleting a legacy active attachment.
        var retainedNames = retainedPaths.Select(path => Path.GetFileName(path.Split('?', '#')[0])).ToHashSet(comparer);
        var cutoff = DateTime.UtcNow - GracePeriod;
        var removed = 0;
        foreach (var candidate in FindUploads(root))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsGeneratedUpload(candidate.FullPath) || retainedNames.Contains(candidate.Name) || retainedPaths.Contains(candidate.RelativePath))
                continue;
            if (TryRemove(root, candidate, cutoff))
                removed++;
        }
        return removed;
    }

    /// <summary>Every reference in the database. A failed lookup throws; it is never treated as an empty database.</summary>
    private async Task<List<FileRow>> LoadReferencesAsync(CancellationToken cancellationToken)
    {
        await using var connection = TaskRiteDatabase.From(_configuration).CreateConnection();
        // Include active and retained trash rows.
        var rows = (await connection.QueryAsync<FileRow>(new CommandDefinition($"""
            SELECT File_Path AS FilePath, CAST(CASE WHEN Is_Deleted=1 AND Deleted_At<{connection.Dialect().DateAdd("day", "-30", "SYSUTCDATETIME()")} THEN 1 ELSE 0 END AS bit) AS Expired
            FROM dbo.CDN_Files
            """, cancellationToken: cancellationToken))).ToList();
        // Migration retains original files for backup/rollback. Cleanup is a separate operator task.
        rows.AddRange(await connection.QueryAsync<FileRow>(new CommandDefinition("SELECT OriginalReference AS FilePath, CAST(0 AS bit) AS Expired FROM dbo.PrivateStorageMigration WHERE Area='cdn'", cancellationToken: cancellationToken)));
        return rows;
    }

    /// <summary>Files at module/product/name. Links are never followed.</summary>
    private static IEnumerable<UploadedFile> FindUploads(string root)
    {
        foreach (var module in CdnModules.All)
        {
            var moduleDirectory = FileStoragePaths.Resolve(root, module);
            if (!Directory.Exists(moduleDirectory) || IsLink(moduleDirectory))
                continue;
            foreach (var productDirectory in Directory.EnumerateDirectories(moduleDirectory))
            {
                var directoryName = Path.GetFileName(productDirectory);
                if (!int.TryParse(directoryName, out var productId) || productId <= 0 || IsLink(productDirectory))
                    continue;
                if (directoryName != productId.ToString(CultureInfo.InvariantCulture))
                    continue;
                foreach (var path in Directory.EnumerateFiles(productDirectory))
                    yield return new UploadedFile(module, productId, path);
            }
        }
    }

    /// <summary>Only server-generated upload names are candidates; unrecognized legacy files are preserved.</summary>
    private static bool IsGeneratedUpload(string path)
    {
        var name = Path.GetFileName(path);
        return name.Length >= GeneratedNameLength + ".x".Length
            && name[GeneratedNameLength] == '.'
            && Guid.TryParseExact(name[..GeneratedNameLength], "N", out _)
            && !IsLink(path);
    }

    private bool TryRemove(string root, UploadedFile file, DateTime cutoff)
    {
        try
        {
            if (File.GetLastWriteTimeUtc(file.FullPath) >= cutoff)
                return false;
            File.Delete(FileStoragePaths.Resolve(root, file.RelativePath));
            return true;
        }
        catch (IOException)
        {
            // Open copies and transient failures are retried on the next pass.
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            _logger.LogWarning("CDN reconciliation could not remove a candidate file. ProductId={ProductId}", file.ProductId);
            return false;
        }
    }

    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private readonly struct UploadedFile(string module, int productId, string fullPath)
    {
        public readonly int ProductId = productId;
        public readonly string FullPath = fullPath;
        public readonly string Name = Path.GetFileName(fullPath);
        public readonly string RelativePath = $"{module}/{productId}/{Path.GetFileName(fullPath)}";
    }

    private sealed class FileRow
    {
        public string FilePath { get; set; } = "";
        public bool Expired { get; set; }
    }
}
