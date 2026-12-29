namespace TaskRite.Api.Application.Products;

public interface IProductNotificationService
{
    Task SendInvitationNotificationAsync(int invitedUserId, string productName, string roleName, CancellationToken cancellationToken = default);
    Task SendInvitationEmailAsync(string invitedEmail, string invitedDisplayName, string productName, string roleName, string invitedByDisplayName, string invitationUrl, CancellationToken cancellationToken = default, Guid? deliveryAttemptId = null, int? deliveryEntityId = null);
    Task SendMemberAddedEmailAsync(string memberEmail, string memberDisplayName, string productName, string roleName, CancellationToken cancellationToken = default);
}

