using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Auth;

public static class UserRegistrationTransaction
{
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);

    public static async Task LockAndCheckAsync(DbConnection connection, DbTransaction transaction, string username, string email, CancellationToken cancellationToken)
    {
        await LockAsync(transaction, cancellationToken);
        if (await connection.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM dbo.Users WHERE (Username=@username OR Mail=@email) AND Is_Delete=0", new { username, email }, transaction, cancellationToken: cancellationToken)) > 0)
            throw new RegistrationConflictException();
    }

    /// <summary>
    /// One short lock for everything that gives a user a name or an address: registration, invitation signup and
    /// user administration. Taken before any user row is locked.
    /// </summary>
    public static async Task LockAsync(DbTransaction transaction, CancellationToken cancellationToken)
    {
        if (!await transaction.LockAsync("TaskRite:UserRegistration", LockTimeout, cancellationToken))
            throw new InvalidOperationException("Registration is busy. Retry later.");
    }

    /// <summary>Needs <see cref="LockAsync"/>.</summary>
    public static async Task RequireFreeEmailAsync(DbConnection connection, DbTransaction transaction, string email, int userId, CancellationToken cancellationToken)
    {
        if (await connection.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM dbo.Users WHERE Mail=@email AND ID<>@userId AND Is_Delete=0", new { email, userId }, transaction, cancellationToken: cancellationToken)) > 0)
            throw new RegistrationConflictException();
    }
}
