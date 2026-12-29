using TaskRite.Api.Application.UserManagement.Models;

namespace TaskRite.Api.Application.UserManagement;

public interface IUserManagementEmailSender
{
    Task SendPasswordEmailAsync(UserPasswordEmailMessage message, CancellationToken cancellationToken = default);
}

