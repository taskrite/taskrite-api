using TaskRite.Api.Application.Cdn.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Models;
using TaskRite.Api.Application.Tasks.Models;

namespace TaskRite.Api.Application.Tasks;

public interface ITaskAttachmentService
{
    Task<OperationResult<CreateAttachmentResponseDto>> AddAttachmentAsync(
        int taskId,
        int userId,
        AddAttachmentRequest? request);

    Task<OperationResult<SuccessResponseDto>> DeleteAttachmentAsync(
        int taskId,
        int attachmentId,
        int userId);
}
