using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Billing.Models;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.Cdn.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class CdnEntityAuthorizationTests
{
    private const int UserId = 10;
    private const int ProductId = 20;
    private static readonly byte[] FileBytes = "hello"u8.ToArray();

    [Fact]
    public async Task Download_AuthorizedUserDownloadsAllowedFile()
    {
        var repository = CreateRepository(File("chat", 300));
        var workItems = new FakeWorkItemAccessService();
        workItems.SetChatGroup(300, ProductId, canAccess: true);
        var storage = new FakeCdnStorage();
        var service = CreateService(repository, workItems, storage);

        var result = await service.DownloadAsync(UserId, 1);

        Assert.True(result.Succeeded);
        Assert.Equal(FileBytes, result.Value!.Bytes);
        Assert.True(storage.ReadCalled);
    }

    [Fact]
    public async Task Upload_RequiresDestinationEntityAuthorization()
    {
        var repository = CreateRepository(File("tickets", 400));
        var workItems = new FakeWorkItemAccessService();
        workItems.SetTicket(400, ProductId, canAccess: false);
        var service = CreateService(repository, workItems);

        var result = await service.UploadAsync(UserId, UploadRequest("tickets", 400));

        Assert.False(result.Succeeded);
        Assert.Equal(OperationErrorType.Forbidden, result.ErrorType);
        Assert.False(repository.FileInserted);
    }

    [Fact]
    public async Task Download_PrivateChatAttachmentRequiresGroupMembership()
    {
        var repository = CreateRepository(File("chat", 300));
        var workItems = new FakeWorkItemAccessService();
        workItems.SetChatGroup(300, ProductId, canAccess: false);
        var storage = new FakeCdnStorage();
        var service = CreateService(repository, workItems, storage);

        var result = await service.DownloadAsync(UserId, 1);

        Assert.False(result.Succeeded);
        Assert.Equal(OperationErrorType.Forbidden, result.ErrorType);
        Assert.False(storage.ReadCalled);
    }

    [Fact]
    public async Task List_PrivateChatAttachmentsRequiresGroupMembership()
    {
        var repository = CreateRepository(File("chat", 300));
        var workItems = new FakeWorkItemAccessService();
        workItems.SetChatGroup(300, ProductId, canAccess: false);
        var service = CreateService(repository, workItems);

        var result = await service.GetFilesAsync(UserId, ProductId, "chat", 300);

        Assert.False(result.Succeeded);
        Assert.Equal(OperationErrorType.Forbidden, result.ErrorType);
        Assert.False(repository.FilesListed);
    }

    [Fact]
    public async Task Download_RestrictedTicketAttachmentRequiresTicketAccess()
    {
        var repository = CreateRepository(File("tickets", 400));
        var workItems = new FakeWorkItemAccessService();
        workItems.SetTicket(400, ProductId, canAccess: false);
        var service = CreateService(repository, workItems);

        var result = await service.DownloadAsync(UserId, 1);

        Assert.False(result.Succeeded);
        Assert.Equal(OperationErrorType.Forbidden, result.ErrorType);
    }

    [Fact]
    public async Task Download_RestrictedTaskAttachmentRequiresTaskAccess()
    {
        var repository = CreateRepository(File("tasks", 500));
        var workItems = new FakeWorkItemAccessService();
        workItems.SetTask(500, ProductId, canAccess: false);
        var service = CreateService(repository, workItems);

        var result = await service.DownloadAsync(UserId, 1);

        Assert.False(result.Succeeded);
        Assert.Equal(OperationErrorType.Forbidden, result.ErrorType);
    }

    [Fact]
    public async Task Download_FileFromAnotherProductIsDenied()
    {
        var repository = CreateRepository(File("general", null, productId: 999));
        repository.ProductAccess[(999, UserId)] = false;
        var service = CreateService(repository, new FakeWorkItemAccessService());

        var result = await service.DownloadAsync(UserId, 1);

        Assert.False(result.Succeeded);
        Assert.Equal(OperationErrorType.Unauthorized, result.ErrorType);
    }

    [Fact]
    public async Task List_CannotBypassAuthorizationByChangingModuleOrEntityId()
    {
        var repository = CreateRepository(File("tickets", 400));
        var workItems = new FakeWorkItemAccessService();
        workItems.SetTicket(400, ProductId, canAccess: true);
        var service = CreateService(repository, workItems);

        var result = await service.GetFilesAsync(UserId, ProductId, "chat", 400);

        Assert.False(result.Succeeded);
        Assert.NotEqual(OperationErrorType.None, result.ErrorType);
        Assert.False(repository.FilesListed);
    }

    [Fact]
    public async Task Delete_ReadOnlyUserCannotDeleteRestrictedAttachment()
    {
        var repository = CreateRepository(File("tasks", 500, uploadedBy: 99));
        repository.DeleteAllowed = false;
        var workItems = new FakeWorkItemAccessService();
        workItems.SetTask(500, ProductId, canAccess: true);
        var service = CreateService(repository, workItems);

        var result = await service.DeleteAsync(UserId, 1, ProductId);

        Assert.False(result.Succeeded);
        Assert.Equal(OperationErrorType.Forbidden, result.ErrorType);
        Assert.False(repository.SoftDeleted);
    }

    [Fact]
    public async Task Delete_UploaderWithEntityAccessCanDeleteAttachment()
    {
        var repository = CreateRepository(File("tasks", 500, uploadedBy: UserId));
        var workItems = new FakeWorkItemAccessService();
        workItems.SetTask(500, ProductId, canAccess: true);
        var service = CreateService(repository, workItems);

        var result = await service.DeleteAsync(UserId, 1, ProductId);

        Assert.True(result.Succeeded);
        Assert.True(repository.SoftDeleted);
    }

    [Fact]
    public async Task Download_DirectFileIdStillEnforcesEntityAuthorization()
    {
        var repository = CreateRepository(File("tickets", 400));
        var workItems = new FakeWorkItemAccessService();
        workItems.SetTicket(400, ProductId, canAccess: false);
        var storage = new FakeCdnStorage();
        var service = CreateService(repository, workItems, storage);

        var result = await service.DownloadAsync(UserId, 1);

        Assert.False(result.Succeeded);
        Assert.Equal(OperationErrorType.Forbidden, result.ErrorType);
        Assert.False(storage.ReadCalled);
    }

    [Fact]
    public async Task Download_MissingOrDeletedEntityDoesNotExposeFile()
    {
        var repository = CreateRepository(File("tasks", 500));
        var workItems = new FakeWorkItemAccessService();
        var storage = new FakeCdnStorage();
        var service = CreateService(repository, workItems, storage);

        var result = await service.DownloadAsync(UserId, 1);

        Assert.False(result.Succeeded);
        Assert.Equal(OperationErrorType.NotFound, result.ErrorType);
        Assert.False(storage.ReadCalled);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Upload_failure_cleans_known_rollback_but_preserves_uncertain_commit(bool uncertain)
    {
        var repository = CreateRepository(File("general", null));
        repository.InsertError = uncertain ? new UploadCommitUncertainException() : new IOException("Synthetic metadata failure");
        var storage = new FakeCdnStorage();
        var service = CreateService(repository, new FakeWorkItemAccessService(), storage);
        if (uncertain)
            await Assert.ThrowsAsync<UploadCommitUncertainException>(() => service.UploadAsync(UserId, UploadRequest("general", null)));
        else
            await Assert.ThrowsAsync<IOException>(() => service.UploadAsync(UserId, UploadRequest("general", null)));
        Assert.True(storage.Saved);
        Assert.Equal(!uncertain, storage.Deleted);
    }

    private static CdnService CreateService(FakeCdnRepository repository, FakeWorkItemAccessService workItems, FakeCdnStorage? storage = null)
    {
        return new CdnService(new FakeBillingService(), repository, storage ?? new FakeCdnStorage(), new FakeCdnRealtimeNotifier(), new CdnEntityAuthorizer(workItems));
    }

    [Fact]
    public async Task Streaming_rechecks_membership_and_permissions_before_opening_storage()
    {
        var repository = CreateRepository(File("tasks", 100));
        var access = new FakeWorkItemAccessService();
        access.SetTask(100, ProductId, true);
        var storage = new FakeCdnStorage();
        var service = CreateService(repository, access, storage);
        var first = await service.StreamDownloadAsync(UserId, 1);
        Assert.True(first.Succeeded);
        Assert.NotNull(first.Value!.Content);
        await first.Value.Content.DisposeAsync();
        Assert.Empty(first.Value.Bytes);
        access.SetTask(100, ProductId, false);
        storage.ReadCalled = false;
        Assert.False((await service.StreamDownloadAsync(UserId, 1)).Succeeded);
        Assert.False(storage.ReadCalled);
        access.SetTask(100, ProductId, true);
        repository.ProductAccess[(ProductId, UserId)] = false;
        Assert.False((await service.StreamDownloadAsync(UserId, 1)).Succeeded);
        Assert.False(storage.ReadCalled);
        Assert.False((await service.StreamDownloadAsync(0, 1)).Succeeded);
    }

    [Fact]
    public async Task Streaming_rejects_wrong_tenant_object_reference_even_for_an_authorized_file_row()
    {
        var file = File("tasks", 100);
        file.FilePath = "r2:v1/cdn/tasks/999/foreign.txt";
        var repository = CreateRepository(file);
        var access = new FakeWorkItemAccessService();
        access.SetTask(100, ProductId, true);
        var storage = new FakeCdnStorage();
        var result = await CreateService(repository, access, storage).StreamDownloadAsync(UserId, 1);
        Assert.False(result.Succeeded);
        Assert.False(storage.ReadCalled);
    }

    private static FakeCdnRepository CreateRepository(CdnStoredFile file)
    {
        var repository = new FakeCdnRepository { File = file };
        repository.ProductAccess[(file.ProductId, UserId)] = true;
        return repository;
    }

    private static CdnStoredFile File(string module, int? entityId, int productId = ProductId, int uploadedBy = UserId)
    {
        return new CdnStoredFile
        {
            Id = 1,
            ProductId = productId,
            UploadedBy = uploadedBy,
            Module = module,
            EntityId = entityId,
            OriginalName = "allowed.txt",
            StoredName = "stored.txt",
            FilePath = "stored/path.txt",
            MimeType = "text/plain",
            FileSize = FileBytes.Length
        };
    }

    private static CdnUploadRequest UploadRequest(string module, int? entityId)
    {
        return new CdnUploadRequest
        {
            ProductId = ProductId,
            Module = module,
            EntityId = entityId,
            OriginalName = "upload.txt",
            MimeType = "text/plain",
            FileSize = FileBytes.Length,
            HeaderBytes = FileBytes,
            WriteToStreamAsync = (stream, token) => stream.WriteAsync(FileBytes, token).AsTask()
        };
    }

    private sealed class FakeCdnRepository : ICdnRepository
    {
        public CdnStoredFile? File { get; init; }
        public Dictionary<(int ProductId, int UserId), bool> ProductAccess { get; } = new();
        public bool DeleteAllowed { get; set; } = true;
        public bool FilesListed { get; private set; }
        public Exception? InsertError { get; set; }
        public bool FileInserted { get; private set; }
        public bool SoftDeleted { get; private set; }

        public Task<bool> HasProductAccessAsync(int productId, int userId, CancellationToken cancellationToken = default)
            => Task.FromResult(ProductAccess.TryGetValue((productId, userId), out var allowed) && allowed);

        public async Task<int> InsertFileAtomicallyAsync(CdnStoredFile file, Func<CancellationToken, Task<string>> save, CancellationToken cancellationToken = default)
        {
            file.FilePath = await save(cancellationToken);
            FileInserted = true;
            if (InsertError != null)
                throw InsertError;
            return file.Id;
        }

        public Task<CdnStoredFile?> GetFileForDownloadAsync(int id, CancellationToken cancellationToken = default)
            => Task.FromResult(id == File?.Id ? File : null);

        public Task<IReadOnlyList<FileItemDto>> GetFilesAsync(int productId, string? module, int? entityId, CancellationToken cancellationToken = default)
        {
            FilesListed = true;
            if (File == null || File.ProductId != productId)
                return Task.FromResult<IReadOnlyList<FileItemDto>>(Array.Empty<FileItemDto>());
            if (module != null && !File.Module.Equals(module, StringComparison.OrdinalIgnoreCase))
                return Task.FromResult<IReadOnlyList<FileItemDto>>(Array.Empty<FileItemDto>());
            if (entityId.HasValue && File.EntityId != entityId.Value)
                return Task.FromResult<IReadOnlyList<FileItemDto>>(Array.Empty<FileItemDto>());

            return Task.FromResult<IReadOnlyList<FileItemDto>>(new[]
            {
                new FileItemDto
                {
                    id = File.Id,
                    originalName = File.OriginalName,
                    mimeType = File.MimeType,
                    fileSize = File.FileSize,
                    uploadedBy = File.UploadedBy,
                    module = File.Module,
                    entityId = File.EntityId,
                    url = $"/api/cdn/file/{File.Id}"
                }
            });
        }

        public Task<bool> CanDeleteFileAsync(CdnStoredFile file, int userId, CancellationToken cancellationToken = default)
            => Task.FromResult(DeleteAllowed);

        public Task SoftDeleteFileAsync(int id, int productId, int userId, CancellationToken cancellationToken = default)
        {
            SoftDeleted = true;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeCdnStorage : ICdnStorage
    {
        public bool Saved { get; private set; }
        public bool Deleted { get; private set; }
        public bool ReadCalled { get; set; }

        public Task<string> SaveAsync(
            string module,
            int productId,
            string storedName,
            Func<Stream, CancellationToken, Task> writeToStreamAsync,
            CancellationToken cancellationToken = default)
        {
            Saved = true;
            return Task.FromResult("stored/path.txt");
        }

        public Task<byte[]?> ReadAsync(string filePath, CancellationToken cancellationToken = default)
        {
            ReadCalled = true;
            return Task.FromResult<byte[]?>(FileBytes);
        }

        public Task DeleteIfExistsAsync(string filePath, CancellationToken cancellationToken = default)
        {
            Deleted = true;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeCdnRealtimeNotifier : ICdnRealtimeNotifier
    {
        public Task FileUploadedAsync(int productId, CdnFileUploadedNotification notification, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task FileDeletedAsync(CdnFileDeletedNotification notification, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeWorkItemAccessService : IWorkItemAccessService
    {
        private readonly Dictionary<int, (int ProductId, bool CanAccess)> _chatGroups = new();
        private readonly Dictionary<int, (int ProductId, bool CanAccess)> _tasks = new();
        private readonly Dictionary<int, (int ProductId, bool CanAccess)> _tickets = new();

        public void SetChatGroup(int groupId, int productId, bool canAccess) => _chatGroups[groupId] = (productId, canAccess);
        public void SetTask(int taskId, int productId, bool canAccess) => _tasks[taskId] = (productId, canAccess);
        public void SetTicket(int ticketId, int productId, bool canAccess) => _tickets[ticketId] = (productId, canAccess);

        public Task<int?> GetChatGroupProductIdAsync(int groupId, CancellationToken cancellationToken = default)
            => Task.FromResult(_chatGroups.TryGetValue(groupId, out var item) ? item.ProductId : (int?)null);

        public Task<int?> GetTaskProductIdAsync(int taskId, CancellationToken cancellationToken = default)
            => Task.FromResult(_tasks.TryGetValue(taskId, out var item) ? item.ProductId : (int?)null);

        public Task<int?> GetSupportTicketProductIdAsync(int ticketId, CancellationToken cancellationToken = default)
            => Task.FromResult(_tickets.TryGetValue(ticketId, out var item) ? item.ProductId : (int?)null);

        public Task<bool> CanAccessChatGroupAsync(int groupId, int userId, CancellationToken cancellationToken = default)
            => Task.FromResult(_chatGroups.TryGetValue(groupId, out var item) && item.CanAccess);

        public Task<bool> CanAccessChatMessageAsync(int messageId, int userId, CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<bool> CanAccessTaskAsync(int taskId, int userId, CancellationToken cancellationToken = default)
            => Task.FromResult(_tasks.TryGetValue(taskId, out var item) && item.CanAccess);

        public Task<bool> CanAccessSupportTicketAsync(int ticketId, int userId, CancellationToken cancellationToken = default)
            => Task.FromResult(_tickets.TryGetValue(ticketId, out var item) && item.CanAccess);

        public Task<bool> CanAccessSupportTicketProductAsync(int productId, int userId, CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<bool> CanLinkSupportTicketToChatGroupAsync(int ticketId, int groupId, int userId, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    private sealed class FakeBillingService : IBillingService
    {
        public Task<OperationResult<BillingOverviewDto>> GetCurrentAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(OperationResult<BillingOverviewDto>.Success(new BillingOverviewDto()));

        public Task<OperationResult<AccountEntitlementsResponse>> GetCurrentEntitlementsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<OperationResult<ChangePlanResultDto>> ChangeCurrentPlanAsync(ChangePlanRequestDto request, CancellationToken cancellationToken = default)
            => Task.FromResult(OperationResult<ChangePlanResultDto>.Success(new ChangePlanResultDto()));

        public Task<OperationResult<ChangePlanResultDto>> CompletePaymentCallbackAsync(BillingPaymentCallbackRequestDto request, CancellationToken cancellationToken = default)
            => Task.FromResult(OperationResult<ChangePlanResultDto>.Success(new ChangePlanResultDto()));

        public Task<BillingLimitCheck> CheckCurrentAccountLimitAsync(string metricKey, CancellationToken cancellationToken = default)
            => Task.FromResult(BillingLimitCheck.Allowed(metricKey));

        public Task<BillingLimitCheck> CheckProductAccountLimitAsync(int productId, string metricKey, CancellationToken cancellationToken = default)
            => Task.FromResult(BillingLimitCheck.Allowed(metricKey));

        public Task<BillingLimitCheck> CheckProductAccountStorageLimitAsync(int productId, long incomingFileBytes, CancellationToken cancellationToken = default)
            => Task.FromResult(BillingLimitCheck.Allowed("storage"));

        public Task<BillingFeatureCheck> CheckProductAccountFeatureAsync(int productId, string featureKey, CancellationToken cancellationToken = default)
            => Task.FromResult(BillingFeatureCheck.Allowed(featureKey));

        public Task<int?> GetCurrentAccountIdAsync(CancellationToken cancellationToken = default) => Task.FromResult<int?>(1);
    }
}
