using TaskRite.Api.Application.Products.Models;

namespace TaskRite.Api.Application.Products;

public interface IProductInvitationRepository
{
    Task<IReadOnlyCollection<InvitationDto>> GetInvitationsAsync(int productId, CancellationToken cancellationToken = default);
    Task<int?> GetUserIdByEmailAsync(string email, CancellationToken cancellationToken = default);
    Task<int?> GetUserIdByUsernameAsync(string username, CancellationToken cancellationToken = default);
    Task<InvitationCreateResult> CreateInvitationAsync(InvitationCreateDto dto, int? invitedUserId, int invitedByUserId, string roleName, string token, DateTime tokenExpiry, CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<InvitationDto>> GetMyInvitationsAsync(int userId, CancellationToken cancellationToken = default);
    Task<InvitationProcessInfo?> GetInvitationProcessInfoAsync(int invitationId, CancellationToken cancellationToken = default);
    Task<InvitationLookupDto?> GetInvitationByTokenAsync(string token, CancellationToken cancellationToken = default);
    Task<int> CreateInvitedUserAndAcceptInvitationAsync(string token, InvitationSignupDto dto, string passwordHash, CancellationToken cancellationToken = default);
    Task AcceptInvitationAsync(int invitationId, int productId, int userId, CancellationToken cancellationToken = default);
    /// <returns>False when the invitation was answered or cancelled meanwhile.</returns>
    Task<bool> RejectInvitationAsync(int invitationId, CancellationToken cancellationToken = default);
    Task<InvitationCancelInfo?> GetInvitationCancelInfoAsync(int invitationId, CancellationToken cancellationToken = default);
    /// <returns>False when the invitation was answered or cancelled meanwhile.</returns>
    Task<bool> CancelInvitationAsync(int invitationId, CancellationToken cancellationToken = default);
}
