using TaskRite.Api.Application.Admin.Models;

namespace TaskRite.Api.Application.Admin;

public interface IAdminMfaService
{
    bool IsConfigured(SystemAdminRecord admin);
    bool VerifyTotp(SystemAdminRecord admin, string? code);
}
