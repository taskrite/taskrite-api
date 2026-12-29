using TaskRite.Api.Application.Common;
namespace TaskRite.Api.Application.Billing;

public sealed record WorkspaceAccount(int Id, string Name, string Role, bool IsOwner = false);
public sealed record WorkspaceAccounts(IReadOnlyCollection<WorkspaceAccount> Accounts, bool CanCreateCompany);
public interface IWorkspaceAccountRepository
{
    Task<WorkspaceAccounts> GetAsync(int userId, CancellationToken ct = default);
    Task<OperationResult<WorkspaceAccount>> CreateAsync(int userId, string name, CancellationToken ct = default);
}
