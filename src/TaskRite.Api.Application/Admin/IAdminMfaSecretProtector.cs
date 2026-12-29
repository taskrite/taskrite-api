namespace TaskRite.Api.Application.Admin;

public interface IAdminMfaSecretProtector
{
    string Unprotect(string storedSecret);
}
