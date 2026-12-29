using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Products.Models;

namespace TaskRite.Api.Application.Products;

public interface IProductInvitationService
{
    Task<OperationResult<InvitationListResponseDto>> GetInvitationsAsync(int id, CancellationToken cancellationToken = default);
    Task<OperationResult<InvitationResponseDto>> CreateInvitationAsync(InvitationCreateDto dto, CancellationToken cancellationToken = default);
    Task<OperationResult<InvitationLookupDto>> GetInvitationByTokenAsync(string token, CancellationToken cancellationToken = default);
    Task<OperationResult<ProductSuccessResponseDto>> AcceptInvitationByTokenAsync(InvitationSignupDto dto, CancellationToken cancellationToken = default);
    Task<OperationResult<IReadOnlyCollection<InvitationDto>>> GetMyInvitationsAsync(CancellationToken cancellationToken = default);
    Task<OperationResult<ProductSuccessResponseDto>> AcceptInvitationAsync(int id, CancellationToken cancellationToken = default);
    Task<OperationResult<ProductSuccessResponseDto>> RejectInvitationAsync(int id, CancellationToken cancellationToken = default);
    Task<OperationResult<ProductSuccessResponseDto>> CancelInvitationAsync(int id, CancellationToken cancellationToken = default);
}
