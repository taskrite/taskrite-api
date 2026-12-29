using System.Data.Common;
using Dapper;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Products;

/// <summary>An invitation is addressed to an e-mail address; it belongs to an account only after that account proved the address.</summary>
internal static class PendingInvitationBinding
{
    /// <summary>Call in the transaction that verifies the address, so that a verified user always finds the open invitations.</summary>
    public static Task BindToVerifiedUserAsync(DbConnection connection, DbTransaction transaction, int userId, string email, CancellationToken cancellationToken)
        => connection.ExecuteAsync(new CommandDefinition(@"
            UPDATE dbo.Product_Invitations SET Invited_User_ID = @userId
            WHERE Invited_Email = @email AND Invited_User_ID IS NULL
              AND Status = 0 AND Token_Expiry > SYSUTCDATETIME()
              AND Product_ID IN (SELECT p.ID FROM dbo.Products p WHERE p.Deleted_At IS NULL)",
            new { userId, email = email.Trim() }, transaction, cancellationToken: cancellationToken));

    /// <summary>
    /// The invited account when it may own the invitation already, else null. An unverified account is locked as well:
    /// its verification waits until the invitation is stored, and then binds it.
    /// </summary>
    public static Task<int?> FindVerifiedUserAsync(DbConnection connection, DbTransaction transaction, int? invitedUserId, CancellationToken cancellationToken)
        => connection.ExecuteScalarAsync<int?>(new CommandDefinition(
            $"SELECT CASE WHEN IsEmailVerified = 1 AND Is_Delete = 0 THEN ID END FROM dbo.Users WHERE ID = @invitedUserId{connection.Dialect().ForShare()}",
            new { invitedUserId }, transaction, cancellationToken: cancellationToken));
}
