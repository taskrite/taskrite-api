using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.CustomerTicketing.Models;

namespace TaskRite.Api.Application.CustomerTicketing.Attachments;

/// <summary>Decides who may upload, read and withdraw ticket files, for the operations team and for portal customers.</summary>
public sealed class CustomerTicketAttachmentService : ICustomerTicketAttachmentService
{
    private readonly ICurrentUserService _currentUser;
    private readonly CustomerTicketOperationsAccess _operationsAccess;
    private readonly CustomerPortalAccess _portalAccess;
    private readonly ICustomerTicketingRepository _tickets;
    private readonly ICustomerTicketAttachmentRepository _attachments;
    private readonly CustomerTicketAttachmentStore _store;

    public CustomerTicketAttachmentService(
        ICurrentUserService currentUser,
        CustomerTicketOperationsAccess operationsAccess,
        CustomerPortalAccess portalAccess,
        ICustomerTicketingRepository tickets,
        ICustomerTicketAttachmentRepository attachments,
        CustomerTicketAttachmentStore store)
    {
        _currentUser = currentUser;
        _operationsAccess = operationsAccess;
        _portalAccess = portalAccess;
        _tickets = tickets;
        _attachments = attachments;
        _store = store;
    }

    public async Task<OperationResult<CustomerTicketAttachmentPolicyDto>> GetOperationsPolicyAsync(int productId, CancellationToken cancellationToken = default)
    {
        var access = await AuthorizeOperationsAsync(productId, cancellationToken);
        return access.Succeeded
            ? OperationResult<CustomerTicketAttachmentPolicyDto>.Success(await _store.GetPolicyAsync(productId, cancellationToken))
            : access.ToFailure<CustomerTicketAttachmentPolicyDto>();
    }

    public async Task<OperationResult<CustomerTicketAttachmentDto>> UploadForOperationsAsync(int productId, int ticketId, CustomerTicketAttachmentUpload upload, CancellationToken cancellationToken = default)
    {
        var access = await AuthorizeOperationsAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<CustomerTicketAttachmentDto>();

        var ticket = await _tickets.GetTicketAsync(productId, ticketId, cancellationToken);
        if (ticket == null)
            return OperationResult<CustomerTicketAttachmentDto>.NotFound("Ticket not found.");

        var attachment = new CustomerTicketAttachmentDto
        {
            ProductId = productId,
            CustomerId = ticket.CustomerId,
            TicketId = ticketId,
            UploadedByType = CustomerTicketSenderTypes.Operations,
            UploadedByUserId = _currentUser.UserId
        };
        return await StoreWithinPendingLimitAsync(attachment, upload, cancellationToken);
    }

    public async Task<OperationResult<CustomerTicketAttachmentDownload>> DownloadForOperationsAsync(int productId, string key, CancellationToken cancellationToken = default)
    {
        var access = await AuthorizeOperationsAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<CustomerTicketAttachmentDownload>();

        var attachment = await FindAsync(key, cancellationToken);
        if (attachment == null || attachment.ProductId != productId)
            return OperationResult<CustomerTicketAttachmentDownload>.NotFound();
        return await _store.OpenAsync(attachment, cancellationToken);
    }

    public async Task<OperationResult<bool>> DeleteForOperationsAsync(int productId, string key, CancellationToken cancellationToken = default)
    {
        var access = await AuthorizeOperationsAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<bool>();

        var attachment = await FindAsync(key, cancellationToken);
        if (attachment == null || attachment.ProductId != productId)
            return OperationResult<bool>.NotFound();
        await _store.DeleteAsync(attachment, _currentUser.UserId, cancellationToken);
        return OperationResult<bool>.Success(true);
    }

    public async Task<OperationResult<CustomerTicketAttachmentPolicyDto>> GetPortalPolicyAsync(string accessKey, CancellationToken cancellationToken = default)
    {
        var access = await AuthorizePortalAsync(accessKey, cancellationToken);
        return access.Succeeded
            ? OperationResult<CustomerTicketAttachmentPolicyDto>.Success(await _store.GetPolicyAsync(access.Value!.ProductId, cancellationToken))
            : access.ToFailure<CustomerTicketAttachmentPolicyDto>();
    }

    public async Task<OperationResult<CustomerTicketAttachmentDto>> UploadForPortalAsync(string accessKey, int? ticketId, CustomerTicketAttachmentUpload upload, CancellationToken cancellationToken = default)
    {
        var access = await AuthorizePortalAsync(accessKey, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<CustomerTicketAttachmentDto>();

        var customer = access.Value!;
        if (ticketId.HasValue)
        {
            var ticket = await _tickets.GetTicketAsync(customer.ProductId, ticketId.Value, cancellationToken);
            if (ticket == null || ticket.CustomerId != customer.Id)
                return OperationResult<CustomerTicketAttachmentDto>.NotFound("Ticket not found.");
        }

        var attachment = new CustomerTicketAttachmentDto
        {
            ProductId = customer.ProductId,
            CustomerId = customer.Id,
            TicketId = ticketId,
            UploadedByType = CustomerTicketSenderTypes.Customer
        };
        return await StoreWithinPendingLimitAsync(attachment, upload, cancellationToken);
    }

    public async Task<OperationResult<CustomerTicketAttachmentDownload>> DownloadForPortalAsync(string accessKey, string key, CancellationToken cancellationToken = default)
    {
        var access = await AuthorizePortalAsync(accessKey, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<CustomerTicketAttachmentDownload>();

        var attachment = await FindAsync(key, cancellationToken);
        // Internal files never reach the portal, and a customer only ever sees their own tickets' files.
        if (attachment == null || attachment.IsInternal || !BelongsTo(attachment, access.Value!))
            return OperationResult<CustomerTicketAttachmentDownload>.NotFound();
        // The operations team's file is visible once its message has been sent.
        if (attachment.MessageId == null && attachment.UploadedByType != CustomerTicketSenderTypes.Customer)
            return OperationResult<CustomerTicketAttachmentDownload>.NotFound();
        return await _store.OpenAsync(attachment, cancellationToken);
    }

    public async Task<OperationResult<bool>> DeleteForPortalAsync(string accessKey, string key, CancellationToken cancellationToken = default)
    {
        var access = await AuthorizePortalAsync(accessKey, cancellationToken);
        if (!access.Succeeded)
            return access.ToFailure<bool>();

        var attachment = await FindAsync(key, cancellationToken);
        if (attachment == null || !BelongsTo(attachment, access.Value!) || attachment.UploadedByType != CustomerTicketSenderTypes.Customer)
            return OperationResult<bool>.NotFound();
        // Sent files are part of the conversation record; customers can only withdraw unsent uploads.
        if (attachment.MessageId != null)
            return OperationResult<bool>.Forbidden();

        var actor = await _attachments.GetProductActorUserIdAsync(attachment.ProductId, cancellationToken);
        if (actor is null)
            return OperationResult<bool>.Validation(CustomerTicketAttachmentRules.ErrorUnavailable);
        await _store.DeleteAsync(attachment, actor.Value, cancellationToken);
        return OperationResult<bool>.Success(true);
    }

    private async Task<OperationResult<CustomerTicketAttachmentDto>> StoreWithinPendingLimitAsync(
        CustomerTicketAttachmentDto attachment, CustomerTicketAttachmentUpload upload, CancellationToken cancellationToken)
    {
        var pending = await _attachments.CountPendingAsync(attachment.ProductId, attachment.CustomerId, attachment.UploadedByType, cancellationToken);
        return pending >= CustomerTicketAttachmentRules.MaxPendingPerUploader
            ? OperationResult<CustomerTicketAttachmentDto>.Validation(CustomerTicketAttachmentRules.ErrorPendingLimit)
            : await _store.StoreAsync(attachment, upload, cancellationToken);
    }

    private static bool BelongsTo(CustomerTicketAttachmentDto attachment, CustomerTicketCustomerDto customer)
        => attachment.ProductId == customer.ProductId && attachment.CustomerId == customer.Id;

    private async Task<CustomerTicketAttachmentDto?> FindAsync(string key, CancellationToken cancellationToken)
    {
        var normalized = key?.Trim().ToUpperInvariant();
        if (!CustomerTicketAttachmentRules.IsKey(normalized))
            return null;
        // The repository only returns live (not deleted) attachments.
        return await _attachments.GetByKeyAsync(normalized!, cancellationToken);
    }

    private async Task<OperationResult> AuthorizeOperationsAsync(int productId, CancellationToken cancellationToken)
    {
        var access = await _operationsAccess.EnsureProductAccessAsync(productId, cancellationToken);
        if (!access.Succeeded)
            return access;
        return await _attachments.IsAvailableAsync(cancellationToken)
            ? access
            : OperationResult.Validation(CustomerTicketAttachmentRules.ErrorUnavailable);
    }

    private async Task<OperationResult<CustomerTicketCustomerDto>> AuthorizePortalAsync(string accessKey, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(accessKey))
            return OperationResult<CustomerTicketCustomerDto>.NotFound("Access key is invalid.");
        var access = await _portalAccess.AuthorizeAsync(accessKey, cancellationToken);
        if (!access.Succeeded)
            return access;
        return await _attachments.IsAvailableAsync(cancellationToken)
            ? access
            : OperationResult<CustomerTicketCustomerDto>.Validation(CustomerTicketAttachmentRules.ErrorUnavailable);
    }
}
