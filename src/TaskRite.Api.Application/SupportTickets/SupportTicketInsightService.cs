using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public sealed class SupportTicketInsightService : ISupportTicketInsightService
{
    public const int RequesterHistoryLimit = 5;

    private readonly ICurrentUserService _currentUser;
    private readonly IProductAccessService _productAccess;
    private readonly ISupportTicketInsightRepository _repository;

    public SupportTicketInsightService(ICurrentUserService currentUser, IProductAccessService productAccess, ISupportTicketInsightRepository repository)
    {
        _currentUser = currentUser;
        _productAccess = productAccess;
        _repository = repository;
    }

    public async Task<OperationResult<RequesterHistory>> GetRequesterHistoryAsync(int productId, int ticketId, CancellationToken cancellationToken = default)
    {
        var denied = await GuardAsync<RequesterHistory>(productId, ticketId, cancellationToken);
        if (denied != null)
            return denied;
        var history = await _repository.GetRequesterHistoryAsync(productId, ticketId, _currentUser.UserId, RequesterHistoryLimit, cancellationToken);
        return history == null ? OperationResult<RequesterHistory>.Forbidden() : OperationResult<RequesterHistory>.Success(history);
    }

    public async Task<OperationResult<TicketFollowers>> GetFollowersAsync(int productId, int ticketId, CancellationToken cancellationToken = default)
    {
        var denied = await GuardAsync<TicketFollowers>(productId, ticketId, cancellationToken);
        if (denied != null)
            return denied;
        return OperationResult<TicketFollowers>.Success(await ReadFollowersAsync(productId, ticketId, cancellationToken));
    }

    public async Task<OperationResult<TicketFollowers>> SetFollowingAsync(int productId, int ticketId, bool following, CancellationToken cancellationToken = default)
    {
        var denied = await GuardAsync<TicketFollowers>(productId, ticketId, cancellationToken);
        if (denied != null)
            return denied;
        // Only the signed-in user can follow or unfollow themselves.
        if (!await _repository.SetFollowingAsync(productId, ticketId, _currentUser.UserId, following, cancellationToken))
            return OperationResult<TicketFollowers>.ServiceUnavailable("Ticket followers are not available yet");
        return OperationResult<TicketFollowers>.Success(await ReadFollowersAsync(productId, ticketId, cancellationToken));
    }

    private async Task<TicketFollowers> ReadFollowersAsync(int productId, int ticketId, CancellationToken cancellationToken)
    {
        var followers = await _repository.GetFollowersAsync(productId, ticketId, cancellationToken);
        if (followers == null)
            return new TicketFollowers { Available = false };
        return new TicketFollowers { Followers = followers, IsFollowing = followers.Any(item => item.UserId == _currentUser.UserId) };
    }

    private async Task<OperationResult<T>?> GuardAsync<T>(int productId, int ticketId, CancellationToken cancellationToken)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<T>.Unauthorized();
        if (productId <= 0 || ticketId <= 0)
            return OperationResult<T>.NotFound();
        if (!await _productAccess.HasAccessAsync(productId, _currentUser.UserId, cancellationToken))
            return OperationResult<T>.Forbidden();
        if (!await _repository.CanReadTicketAsync(productId, ticketId, _currentUser.UserId, cancellationToken))
            return OperationResult<T>.Forbidden();
        return null;
    }
}
