using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Messages;
using TaskRite.Api.Application.Messages.Models;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class NotificationAuthorizationTests
{
    [Fact]
    public async Task Another_users_notifications_cannot_be_listed_counted_or_marked_all()
    {
        var repo = new Repo();
        var service = new MessageService(new User(), repo);
        Assert.False((await service.GetUserMessagesAsync(9, false, 50)).Succeeded);
        Assert.False((await service.GetUnreadCountAsync(9)).Succeeded);
        Assert.False((await service.MarkAllAsReadAsync(9)).Succeeded);
        Assert.Equal(0, repo.Writes);
        Assert.Equal(0, repo.Reads);
    }

    [Fact]
    public async Task A_notification_owned_by_another_user_cannot_be_read_or_deleted()
    {
        var repo = new Repo();
        var service = new MessageService(new User(), repo);
        Assert.False((await service.MarkAsReadAsync(9)).Succeeded);
        Assert.False((await service.DeleteAsync(9)).Succeeded);
        Assert.Equal(0, repo.Writes);
        Assert.True((await service.MarkAsReadAsync(1)).Succeeded);
        Assert.Equal(1, repo.Writes);
    }

    sealed class User : ICurrentUserService
    {
        public int UserId => 7;
        public bool IsAuthenticated => true;
    }

    sealed class Repo : IMessageRepository
    {
        public int Writes, Reads;
        public Task<bool> MessageBelongsToUserAsync(int id, int user, CancellationToken ct = default) => Task.FromResult(id == 1 && user == 7);

        public Task<IReadOnlyCollection<MessageDto>> GetUserMessagesAsync(int user, bool unread, int limit, CancellationToken ct = default)
        {
            Reads++;
            return Task.FromResult<IReadOnlyCollection<MessageDto>>([]);
        }

        public Task<int> GetUnreadCountAsync(int user, CancellationToken ct = default)
        {
            Reads++;
            return Task.FromResult(0);
        }

        public Task<bool> MarkAsReadAsync(int id, CancellationToken ct = default)
        {
            Writes++;
            return Task.FromResult(true);
        }

        public Task<int> MarkAllAsReadAsync(int user, CancellationToken ct = default)
        {
            Writes++;
            return Task.FromResult(1);
        }

        public Task<bool> DeleteAsync(int id, CancellationToken ct = default)
        {
            Writes++;
            return Task.FromResult(true);
        }
    }
}
