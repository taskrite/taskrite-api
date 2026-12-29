using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.Cdn.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Billing;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Cdn;

public sealed class CdnRepository : ICdnRepository
{
    private static readonly TimeSpan SaveTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);

    private readonly TaskRiteDatabase _database;
    private readonly bool _saas;
    private readonly IConfiguration _configuration;

    public CdnRepository(IConfiguration configuration)
    {
        _configuration = configuration;
        _saas = DeploymentSettings.IsSaaS(configuration);
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<bool> HasProductAccessAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await ProductMembershipAccess.HasAccessAsync(connection, productId, userId, cancellationToken);
    }

    public async Task<int> InsertFileAtomicallyAsync(CdnStoredFile file, Func<CancellationToken, Task<string>> save, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken);
        int? account = _saas ? await AccountQuotaTransaction.ProductAccountAsync(connection, tx, file.ProductId, cancellationToken) : null;
        if (file.UploadRequestId.HasValue)
        {
            var existingId = await FindEarlierUploadAsync(connection, tx, file, cancellationToken);
            if (existingId.HasValue)
            {
                await tx.CommitAsync(cancellationToken);
                return existingId.Value;
            }
        }
        if (account.HasValue)
            await AccountQuotaTransaction.EnsureStorageAsync(connection, tx, account.Value, file.FileSize, cancellationToken);

        // The account admission lock remains held until the private file and metadata finish.
        // A bounded copy avoids durable reservations and releases admission on process/SQL failure.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SaveTimeout);
        file.FilePath = await save(timeout.Token);
        var id = await connection.ExecuteScalarAsync<int>(new CommandDefinition($"""
            INSERT INTO dbo.CDN_Files(Product_ID,Uploaded_By,Module,Entity_ID,Original_Name,Stored_Name,File_Path,Mime_Type,File_Size,UploadRequestId)
            VALUES(@ProductId,@UploadedBy,@Module,@EntityId,@OriginalName,@StoredName,@FilePath,@MimeType,@FileSize,@UploadRequestId){connection.Dialect().ReturnIdentity("ID")}
            """, file, tx, cancellationToken: cancellationToken));
        try
        {
            await tx.CommitAsync(CancellationToken.None);
        }
        catch
        {
            throw new UploadCommitUncertainException();
        }
        return id;
    }

    /// <summary>
    /// The file already stored by the same user with this idempotency key, or null for a first upload. The
    /// application lock makes a simultaneous repeat wait until the first request has finished.
    /// </summary>
    private static async Task<int?> FindEarlierUploadAsync(DbConnection connection, DbTransaction tx, CdnStoredFile file, CancellationToken cancellationToken)
    {
        if (file.UploadRequestId == Guid.Empty)
            throw new AccountQuotaExceededException("Invalid upload idempotency key.");
        if (!await tx.LockAsync($"TaskRite:CdnUpload:{file.ProductId}:{file.UploadedBy}:{file.UploadRequestId:N}", LockTimeout, cancellationToken))
            throw new AccountQuotaExceededException("Upload is busy. Retry with the same idempotency key.");

        var existing = await connection.QueryFirstOrDefaultAsync<ExistingUpload>(new CommandDefinition(
            "SELECT ID AS Id,Is_Deleted AS Deleted,Module,Entity_ID AS EntityId,Original_Name AS OriginalName,Mime_Type AS MimeType,File_Size AS FileSize FROM dbo.CDN_Files WHERE Product_ID=@ProductId AND Uploaded_By=@UploadedBy AND UploadRequestId=@UploadRequestId",
            file, tx, cancellationToken: cancellationToken));
        if (existing == null)
            return null;
        if (existing.Deleted)
            throw new AccountQuotaExceededException("Upload was deleted. Use a new idempotency key for a new upload.");
        if (!existing.IsSameRequest(file))
            throw new AccountQuotaExceededException("Upload idempotency key was already used for another file request.");
        return existing.Id;
    }

    public async Task<CdnStoredFile?> GetFileForDownloadAsync(int id, CancellationToken cancellationToken = default)
    {
        const string sql = @"
            SELECT
                ID AS Id,
                Product_ID AS ProductId,
                Uploaded_By AS UploadedBy,
                ISNULL(Module, '') AS Module,
                Entity_ID AS EntityId,
                Original_Name AS OriginalName,
                Stored_Name AS StoredName,
                File_Path AS FilePath,
                Mime_Type AS MimeType,
                File_Size AS FileSize
            FROM dbo.CDN_Files
            WHERE ID = @Id AND Is_Deleted = 0";

        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<CdnStoredFile>(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
    }

    public async Task<IReadOnlyList<FileItemDto>> GetFilesAsync(int productId, string? module, int? entityId, CancellationToken cancellationToken = default)
    {
        const string sql = @"
            SELECT
                f.ID AS id,
                f.Original_Name AS originalName,
                f.Mime_Type AS mimeType,
                f.File_Size AS fileSize,
                LEFT(CAST(CAST(f.Upload_Date AS datetime2) AS varchar(30)), 16) AS uploadDate,
                ISNULL(CONCAT(up.Name, ' ', up.Surname), '') AS uploaderName,
                f.Uploaded_By AS uploadedBy,
                f.Module AS module,
                f.Entity_ID AS entityId,
                CONCAT('/api/cdn/file/', f.ID) AS url
            FROM dbo.CDN_Files f
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = f.Uploaded_By
            WHERE f.Product_ID = @ProductId
              AND NOT EXISTS(SELECT 1 FROM dbo.Support_Tickets mt WHERE f.Module='tickets' AND mt.ID=f.Entity_ID AND mt.Product_ID=f.Product_ID AND mt.EmailMailboxId IS NOT NULL)
              AND f.Is_Deleted = 0
              AND (@Module IS NULL OR f.Module = @Module)
              AND (@EntityId IS NULL OR f.Entity_ID = @EntityId)
            ORDER BY f.Upload_Date DESC";

        await using var connection = _database.CreateConnection();
        var files = await connection.QueryAsync<FileItemDto>(new CommandDefinition(sql, new { ProductId = productId, Module = module, EntityId = entityId }, cancellationToken: cancellationToken));
        return files.AsList();
    }

    public async Task<bool> CanDeleteFileAsync(CdnStoredFile file, int userId, CancellationToken cancellationToken = default)
    {
        if (file.UploadedBy == userId)
            return true;

        var sql = CdnDeletePermissionSql.For(file.Module);
        if (sql == null)
            return false;

        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            sql,
            new { file.ProductId, file.EntityId, UserId = userId },
            cancellationToken: cancellationToken));
    }

    public async Task SoftDeleteFileAsync(int id, int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var dialect = connection.Dialect();
        var file = await connection.QuerySingleOrDefaultAsync<DeletionTarget>(new CommandDefinition($"""
            SELECT ID AS FileId,Product_ID AS ProductId,ISNULL(Module,'') AS Module,File_Path AS ObjectReference
            FROM dbo.CDN_Files{dialect.Hint("UPDLOCK,HOLDLOCK")}
            WHERE ID=@Id AND Product_ID=@ProductId AND Is_Deleted=0{dialect.ForUpdate()}
            """, new { Id = id, ProductId = productId }, transaction, cancellationToken: cancellationToken));
        if (file is null)
        {
            await transaction.CommitAsync(cancellationToken);
            return;
        }

        file.AccountId = await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
            $"SELECT AccountId FROM dbo.Products{dialect.Hint("HOLDLOCK")}WHERE ID=@productId{dialect.ForShare()}",
            new { productId }, transaction, cancellationToken: cancellationToken));

        var deletionJob = PrivateObjectKey.IsReference(file.ObjectReference) ? CreateDeletionJob(file) : null;

        var changed = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.CDN_Files SET Is_Deleted=1,Deleted_By=@UserId,Deleted_At=SYSUTCDATETIME()
            WHERE ID=@Id AND Product_ID=@ProductId AND Is_Deleted=0
            """, new { Id = id, ProductId = productId, UserId = userId }, transaction, cancellationToken: cancellationToken));
        if (changed != 1)
            throw new InvalidOperationException("CDN file delete state changed before commit.");
        if (deletionJob != null)
        {
            // Same SQL transaction as the access-removing soft delete. A failed enqueue rolls back both.
            await EnqueueDeletionAsync(connection, transaction, deletionJob, cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>The job that removes the R2 object later. Refuses a file whose reference the deletion worker would reject.</summary>
    private CdnObjectDeletionJob CreateDeletionJob(DeletionTarget file)
    {
        var bucket = _configuration["Storage:R2:BucketName"] ?? string.Empty;
        var job = new CdnObjectDeletionJob
        {
            JobId = Guid.NewGuid(),
            FileId = file.FileId,
            ProductId = file.ProductId,
            AccountId = file.AccountId,
            Module = file.Module,
            StorageProvider = "R2",
            BucketName = bucket,
            ObjectReference = file.ObjectReference
        };
        return CdnDeletionReferencePolicy.TryGetKey(job, bucket, out _)
            ? job
            : throw new InvalidOperationException("R2 CDN delete target failed private storage validation.");
    }

    /// <summary>Adds the job, unless one for the same object is still open.</summary>
    private static async Task EnqueueDeletionAsync(DbConnection connection, DbTransaction transaction, CdnObjectDeletionJob job, CancellationToken cancellationToken)
    {
        // The open job may not exist yet, so the object itself is locked. References are longer than a lock name may be.
        var target = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{job.BucketName}/{job.ObjectReference}".ToLowerInvariant())));
        if (!await transaction.LockAsync("TaskRite:CdnDeletion:" + target, LockTimeout, cancellationToken))
            throw new TimeoutException("The deletion queue is busy.");
        var dialect = connection.Dialect();
        // Waits for a worker that is finishing the job right now.
        var openJob = await connection.ExecuteScalarAsync<Guid?>(new CommandDefinition(
            $"SELECT JobId FROM dbo.CdnObjectDeletionJobs{dialect.Hint("UPDLOCK,HOLDLOCK")}WHERE BucketName=@BucketName AND ObjectReference=@ObjectReference AND Status IN ('Pending','Processing','Retry'){dialect.ForUpdate()}",
            new { job.BucketName, job.ObjectReference }, transaction, cancellationToken: cancellationToken));
        if (openJob.HasValue)
            return;
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.CdnObjectDeletionJobs(JobId,FileId,ProductId,AccountId,Module,StorageProvider,BucketName,ObjectReference)
            VALUES(@JobId,@FileId,@ProductId,@AccountId,@Module,'R2',@BucketName,@ObjectReference)
            """, new { job.JobId, job.FileId, job.ProductId, job.AccountId, job.Module, job.BucketName, job.ObjectReference }, transaction, cancellationToken: cancellationToken));
    }

    private sealed class ExistingUpload
    {
        public int Id { get; set; }
        public bool Deleted { get; set; }
        public string Module { get; set; } = "";
        public int? EntityId { get; set; }
        public string OriginalName { get; set; } = "";
        public string MimeType { get; set; } = "";
        public long FileSize { get; set; }

        public bool IsSameRequest(CdnStoredFile file)
            => Module == file.Module
                && EntityId == file.EntityId
                && OriginalName == file.OriginalName
                && MimeType == file.MimeType
                && FileSize == file.FileSize;
    }

    private sealed class DeletionTarget
    {
        public int FileId { get; set; }
        public int ProductId { get; set; }
        public int? AccountId { get; set; }
        public string Module { get; set; } = "";
        public string ObjectReference { get; set; } = "";
    }
}
