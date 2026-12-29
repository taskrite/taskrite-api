using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.UserProfiles;
using TaskRite.Api.Application.UserProfiles.Models;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class ProfileAuthorizationTests
{
    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    [InlineData(0, 1)]
    public async Task ForeignProductReadAndWritesDoNotReachRepository(int allowed, int requested)
    {
        var access = new Access(allowed);
        var repository = new Repository();
        var service = new UserProfileService(new User(), access, repository);
        var read = await service.GetProfileAsync(requested);
        var update = await service.UpdateProfileAsync(requested, new() { Name = "Fixture", SurName = "User" });
        var upload = await service.UploadAvatarAsync(requested, new() { FileName = "private.png", MimeType = "image/png", Base64Data = "AA==" });
        var delete = await service.DeleteAvatarAsync(requested);
        Assert.All(new[] { read.Succeeded, update.Succeeded, upload.Succeeded, delete.Succeeded }, Assert.False);
        Assert.All(new[] { read.ErrorType, update.ErrorType, upload.ErrorType, delete.ErrorType }, error => Assert.Equal(OperationErrorType.Forbidden, error));
        Assert.Null(read.Value);
        Assert.Equal(0, repository.Reads);
        Assert.Equal(0, repository.Writes);
    }

    [Fact]
    public async Task RevocationIsRecheckedOnTheNextCallWithoutChangingThePrincipal()
    {
        var access = new Access(1);
        var repository = new Repository();
        var service = new UserProfileService(new User(), access, repository);
        Assert.True((await service.GetProfileAsync(1)).Succeeded);
        access.Allowed = 0;
        Assert.Equal(OperationErrorType.Forbidden, (await service.GetProfileAsync(1)).ErrorType);
        Assert.Equal(OperationErrorType.Forbidden, (await service.DeleteAvatarAsync(1)).ErrorType);
        Assert.Equal(1, repository.Reads);
        Assert.Equal(0, repository.Writes);
        Assert.Equal(3, access.Checks);
    }

    private sealed class User : ICurrentUserService
    {
        public int UserId => 7;
        public bool IsAuthenticated => true;
    }

    private sealed class Access(int allowed) : IProductAccessService
    {
        public int Allowed = allowed, Checks;

        public Task<bool> HasAccessAsync(int productId, int userId, CancellationToken ct = default)
        {
            Checks++;
            Assert.Equal(7, userId);
            return Task.FromResult(productId == Allowed && Allowed > 0);
        }
    }

    private sealed class Repository : IUserProfileRepository
    {
        public int Reads, Writes;

        public Task<UserProfileDto> GetProfileAsync(int productId, int userId, CancellationToken ct = default)
        {
            Reads++;
            Assert.Equal(1, productId);
            Assert.Equal(7, userId);
            return Task.FromResult(new UserProfileDto { Name = "Fixture" });
        }

        public Task<bool> UpdateProfileAsync(int userId, UpdateUserProfileRequest request, CancellationToken ct = default)
        {
            Writes++;
            return Task.FromResult(true);
        }

        public Task<string> SaveAvatarAsync(int userId, string name, byte[] bytes, CancellationToken ct = default)
        {
            Writes++;
            return Task.FromResult("fixture");
        }

        public Task DeleteAvatarAsync(int userId, CancellationToken ct = default)
        {
            Writes++;
            return Task.CompletedTask;
        }
    }
}
