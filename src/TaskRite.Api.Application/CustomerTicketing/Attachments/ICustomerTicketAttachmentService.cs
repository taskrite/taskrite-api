using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Application.CustomerTicketing.Attachments;

public interface ICustomerTicketAttachmentService
{
    Task<OperationResult<CustomerTicketAttachmentPolicyDto>> GetOperationsPolicyAsync(int productId, CancellationToken cancellationToken = default);
    Task<OperationResult<CustomerTicketAttachmentDto>> UploadForOperationsAsync(int productId, int ticketId, CustomerTicketAttachmentUpload upload, CancellationToken cancellationToken = default);
    Task<OperationResult<CustomerTicketAttachmentDownload>> DownloadForOperationsAsync(int productId, string key, CancellationToken cancellationToken = default);
    Task<OperationResult<bool>> DeleteForOperationsAsync(int productId, string key, CancellationToken cancellationToken = default);

    Task<OperationResult<CustomerTicketAttachmentPolicyDto>> GetPortalPolicyAsync(string accessKey, CancellationToken cancellationToken = default);
    Task<OperationResult<CustomerTicketAttachmentDto>> UploadForPortalAsync(string accessKey, int? ticketId, CustomerTicketAttachmentUpload upload, CancellationToken cancellationToken = default);
    Task<OperationResult<CustomerTicketAttachmentDownload>> DownloadForPortalAsync(string accessKey, string key, CancellationToken cancellationToken = default);
    Task<OperationResult<bool>> DeleteForPortalAsync(string accessKey, string key, CancellationToken cancellationToken = default);
}
