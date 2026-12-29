using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Products;
using TaskRite.Api.Application.Products.Models;
using TaskRite.Api.Infrastructure.Auth;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Billing;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Products;

// Accepting an invitation: the invitation, the sender's permission, the account seat and the membership
// are checked and written in one locking transaction.
public sealed partial class ProductInvitationRepository
{
    public async Task<int> CreateInvitedUserAndAcceptInvitationAsync(string token, InvitationSignupDto dto, string passwordHash, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        // Routing hint only: do not hold an invitation row lock before the product writer gate.
        // The invitation and its product are revalidated inside the locking transaction.
        var candidateProductId = await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
            "SELECT Product_ID FROM dbo.Product_Invitations WHERE Invite_Token=@token", new { token }, cancellationToken: cancellationToken))
            ?? throw new InvalidOperationException("Invitation not found or expired.");
        await using var transaction = await connection.BeginLockingTransactionAsync();
        if (!await ProductMembershipMutationLock.TryAcquireAsync(transaction, candidateProductId, cancellationToken))
            throw new UnauthorizedAccessException("Invitation membership mutation is busy.");

        try
        {
            var signupEmail = await connection.ExecuteScalarAsync<string>(new CommandDefinition(
                "SELECT Invited_Email FROM dbo.Product_Invitations WHERE Invite_Token=@token",
                new { token }, transaction, cancellationToken: cancellationToken))
                ?? throw new InvalidOperationException("Invitation unavailable.");
            await UserRegistrationTransaction.LockAndCheckAsync(connection, transaction, dto.Username, signupEmail, cancellationToken);
            var accountId = await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
                $"SELECT p.AccountId FROM dbo.Product_Invitations i JOIN dbo.Products p ON p.ID=i.Product_ID WHERE i.Invite_Token=@token{_database.Dialect.ForShare("p")}",
                new { token }, transaction, cancellationToken: cancellationToken));
            if (_saas)
            {
                await LockInvitationAccountAsync(connection, transaction, accountId, cancellationToken);
                await AccountQuotaTransaction.EnsureAsync(connection, transaction, accountId!.Value, "MaxUsers", cancellationToken);
            }

            var invitation = await LockOpenInvitationAsync(connection, transaction, token, cancellationToken)
                ?? throw new InvalidOperationException("Invitation not found or expired.");
            if (invitation.ProductId != candidateProductId)
                throw new UnauthorizedAccessException("Invitation product changed.");
            var senderId = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT Invited_By_User_ID FROM dbo.Product_Invitations WHERE Invite_Token=@token",
                new { token }, transaction, cancellationToken: cancellationToken));
            await InvitationGrantGuard.RequireAsync(connection, transaction, invitation.ProductId, senderId, null, invitation.RoleName, cancellationToken);

            await SqlTextStorage.UserAsync(connection, transaction, dto.Username, dto.Name, dto.Surname, invitation.InvitedEmail, passwordHash, cancellationToken);
            var userId = await InsertInvitedUserAsync(connection, transaction, dto, invitation.InvitedEmail, passwordHash, cancellationToken);
            await InsertMembershipAsync(connection, transaction, invitation.ProductId, userId, invitation.RoleId, cancellationToken);
            await connection.ExecuteAsync(new CommandDefinition($@"
                UPDATE dbo.Product_Invitations
                SET Invited_User_ID = @UserId, Status = 1, Response_Date = {TurkeySqlTime.Now}
                WHERE Invite_Token = @Token",
                new { UserId = userId, Token = token }, transaction, cancellationToken: cancellationToken));

            if (_saas)
                await AccountQuotaTransaction.AdmitMemberAsync(connection, transaction, accountId!.Value, userId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return userId;
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task AcceptInvitationAsync(int invitationId, int productId, int userId, CancellationToken cancellationToken = default)
    {
        const int maxAttempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            // The database has rolled the victim's transaction back completely, so repeating it is safe.
            try
            {
                await AcceptInvitationOnceAsync(invitationId, productId, userId, cancellationToken);
                return;
            }
            catch (DbException ex) when (ex.IsDeadlock() && attempt < maxAttempts)
            {
                await Task.Delay(50 * attempt, cancellationToken);
            }
        }
    }

    private async Task AcceptInvitationOnceAsync(int invitationId, int productId, int userId, CancellationToken cancellationToken)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync();
        if (!await ProductMembershipMutationLock.TryAcquireAsync(transaction, productId, cancellationToken))
            throw new UnauthorizedAccessException("Invitation membership mutation is busy.");
        try
        {
            var accountId = await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
                $"SELECT AccountId FROM dbo.Products WHERE ID=@productId{_database.Dialect.ForShare()}",
                new { productId }, transaction, cancellationToken: cancellationToken));
            if (_saas)
                await LockInvitationAccountAsync(connection, transaction, accountId, cancellationToken);

            var roleId = await connection.ExecuteScalarAsync<int?>(new CommandDefinition($@"
                SELECT RoleId FROM dbo.Product_Invitations{_database.Dialect.Hint("UPDLOCK,HOLDLOCK")}
                WHERE Invitation_ID=@invitationId AND Product_ID=@productId AND Invited_User_ID=@userId AND Status=0
                  AND Token_Expiry>SYSUTCDATETIME(){_database.Dialect.ForUpdate()}",
                new { invitationId, productId, userId }, transaction, cancellationToken: cancellationToken))
                ?? throw new InvalidOperationException("Invitation already processed or expired.");
            var senderId = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT Invited_By_User_ID FROM dbo.Product_Invitations WHERE Invitation_ID=@invitationId",
                new { invitationId }, transaction, cancellationToken: cancellationToken));
            await InvitationGrantGuard.RequireAsync(connection, transaction, productId, senderId, userId, ProductRoles.GetNameOrDefault(roleId), cancellationToken);

            if (_saas)
                await AccountQuotaTransaction.AdmitMemberAsync(connection, transaction, accountId!.Value, userId, cancellationToken);
            await AddOrRestoreMembershipAsync(connection, transaction, productId, userId, roleId, cancellationToken);
            await connection.ExecuteAsync(new CommandDefinition($@"
                UPDATE dbo.Product_Invitations
                SET Status = 1, Response_Date = {TurkeySqlTime.Now}
                WHERE Invitation_ID = @Id",
                new { Id = invitationId }, transaction, cancellationToken: cancellationToken));
            await EnsureUserProfileAsync(connection, transaction, userId, cancellationToken);

            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    /// <summary>SaaS only. The lock is held until commit, so the seat check and the insert cannot be separated.</summary>
    private static Task LockInvitationAccountAsync(DbConnection connection, DbTransaction transaction, int? accountId, CancellationToken cancellationToken)
    {
        if (!accountId.HasValue)
            throw new InvalidOperationException("Invitation account unavailable.");
        return AccountQuotaTransaction.LockAsync(connection, transaction, accountId.Value, cancellationToken);
    }

    private static Task<InvitationProcessInfo?> LockOpenInvitationAsync(DbConnection connection, DbTransaction transaction, string token, CancellationToken cancellationToken)
        => connection.QueryFirstOrDefaultAsync<InvitationProcessInfo>(new CommandDefinition($@"
                SELECT
                    pi.Product_ID AS ProductId,
                    pi.Invited_User_ID AS InvitedUserId,
                    pi.Invited_Email AS InvitedEmail,
                    CAST(pi.Status AS int) AS Status,
                    pi.RoleId AS RoleId,
                    pr.Name AS RoleName
                FROM dbo.Product_Invitations pi{connection.Dialect().Hint("UPDLOCK,HOLDLOCK")}
                INNER JOIN dbo.ProductRoles pr ON pr.Id = pi.RoleId
                WHERE pi.Invite_Token = @Token
                  AND pi.Status = 0
                  AND pi.Token_Expiry > SYSUTCDATETIME(){connection.Dialect().ForUpdate("pi")}",
                new { Token = token }, transaction, cancellationToken: cancellationToken));

    private static async Task<int> InsertInvitedUserAsync(DbConnection connection, DbTransaction transaction, InvitationSignupDto dto, string email, string passwordHash, CancellationToken cancellationToken)
    {
        var userId = await connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
                INSERT INTO dbo.Users
                (Username, Password, Mail, Role_ID, Is_Active, Is_Delete, Insert_Datetime, Name, Surname, IsEmailVerified, EmailVerificationToken, EmailVerificationTokenExpiry)
                VALUES
                (@Username, @Password, @Email, 1, 1, 0, {TurkeySqlTime.Now}, @Name, @Surname, 1, NULL, NULL){connection.Dialect().ReturnIdentity("ID")}",
            new { dto.Username, Password = passwordHash, Email = email, dto.Name, dto.Surname }, transaction, cancellationToken: cancellationToken));

        await connection.ExecuteAsync(new CommandDefinition(@"
            INSERT INTO dbo.User_Profiles (User_ID, Name, Surname, Mail)
            VALUES (@UserId, @Name, @Surname, @Email)",
            new { UserId = userId, dto.Name, dto.Surname, Email = email }, transaction, cancellationToken: cancellationToken));

        var fullName = string.Join(' ', new[] { dto.Name, dto.Surname }.Where(part => !string.IsNullOrWhiteSpace(part))).Trim();
        await connection.ExecuteAsync(new CommandDefinition($@"
            INSERT INTO dbo.Principals (Principal_Type, User_ID, Agent_ID, Display_Name, Is_Active, Insert_Datetime)
            VALUES ('USER', @UserId, NULL, @DisplayName, 1, {TurkeySqlTime.Now})",
            new { UserId = userId, DisplayName = fullName.Length > 0 ? fullName : dto.Username }, transaction, cancellationToken: cancellationToken));
        return userId;
    }

    private static Task InsertMembershipAsync(DbConnection connection, DbTransaction transaction, int productId, int userId, int roleId, CancellationToken cancellationToken)
        => connection.ExecuteAsync(new CommandDefinition(@"
            INSERT INTO dbo.Product_Users (Product_ID, User_ID, IS_DELETED, RoleId, Status)
            VALUES (@ProductId, @UserId, 0, @RoleId, 1)",
            new { ProductId = productId, UserId = userId, RoleId = roleId }, transaction, cancellationToken: cancellationToken));

    /// <summary>An active member keeps the current role; a removed member comes back with the invited role and nothing else.</summary>
    private static async Task AddOrRestoreMembershipAsync(DbConnection connection, DbTransaction transaction, int productId, int userId, int roleId, CancellationToken cancellationToken)
    {
        var activeCount = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1) FROM dbo.Product_Users
            WHERE Product_ID = @ProductId AND User_ID = @UserId AND IS_DELETED = 0",
            new { ProductId = productId, UserId = userId }, transaction, cancellationToken: cancellationToken));
        if (activeCount > 0)
            return;

        var deletedCount = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1) FROM dbo.Product_Users
            WHERE Product_ID = @ProductId AND User_ID = @UserId AND IS_DELETED = 1",
            new { ProductId = productId, UserId = userId }, transaction, cancellationToken: cancellationToken));
        if (deletedCount == 0)
        {
            await InsertMembershipAsync(connection, transaction, productId, userId, roleId, cancellationToken);
            return;
        }

        // Members removed by earlier versions still have their old grants.
        await ProductMemberGrants.RemoveAsync(connection, transaction, productId, userId, cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE dbo.Product_Users
            SET IS_DELETED = 0, Updated_Date = {TurkeySqlTime.Now}, RoleId = @RoleId
            WHERE Product_ID = @ProductId AND User_ID = @UserId",
            new { ProductId = productId, UserId = userId, RoleId = roleId }, transaction, cancellationToken: cancellationToken));
    }

    private static async Task EnsureUserProfileAsync(DbConnection connection, DbTransaction transaction, int userId, CancellationToken cancellationToken)
    {
        // Acceptances for different products can run at once, and nothing else keeps the profile unique.
        if (!await transaction.LockAsync("TaskRite:UserProfile:" + userId, EmailLockTimeout, cancellationToken))
            throw new InvalidOperationException("Invitation request is busy.");
        var profileExists = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1) FROM dbo.User_Profiles WHERE User_ID = @UserId",
            new { UserId = userId }, transaction, cancellationToken: cancellationToken));
        if (profileExists > 0)
            return;

        await connection.ExecuteAsync(new CommandDefinition(@"
            INSERT INTO dbo.User_Profiles (User_ID, Name, Surname, Mail)
            SELECT ID, ISNULL(Name, ''), ISNULL(Surname, ''), ISNULL(Mail, '')
            FROM dbo.Users
            WHERE ID = @UserId",
            new { UserId = userId }, transaction, cancellationToken: cancellationToken));
    }
}
