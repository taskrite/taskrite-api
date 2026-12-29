using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Products;
using TaskRite.Api.Application.Products.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Products;

public sealed partial class ProductInvitationRepository : IProductInvitationRepository
{
    private static readonly TimeSpan EmailLockTimeout = TimeSpan.FromSeconds(5);

    private readonly TaskRiteDatabase _database;
    private readonly InstallationTimeZone _timeZone;
    private readonly bool _saas;

    public ProductInvitationRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
        _timeZone = InstallationTimeZone.From(configuration);
        _saas = DeploymentSettings.IsSaaS(configuration);
    }

    public async Task<IReadOnlyCollection<InvitationDto>> GetInvitationsAsync(int productId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var zone = InstallationSqlTime.Literal(_database.Dialect, _timeZone);
        var invitations = await connection.QueryAsync<InvitationDto>(new CommandDefinition($@"
            SELECT
                ISNULL(ed.State,'pending') AS deliveryStatus,
                i.Invitation_ID AS id,
                i.Product_ID AS productId,
                i.Invited_User_ID AS invitedUserId,
                i.Invited_Email AS invitedUserEmail,
                ISNULL(i.Invited_User_Name, '') AS invitedUserName,
                i.Invited_By_User_ID AS invitedByUserId,
                ISNULL(u.Username, '') AS invitedBy,
                CAST(i.Status AS int) AS status,
                i.RoleId AS roleId,
                pr.Name AS roleName,
                CAST(CAST({InstallationSqlTime.FromStored("i.Invited_Date", zone)} AS date) AS varchar(10)) AS invitedDate,
                CAST(CAST({InstallationSqlTime.FromStored("i.Response_Date", zone)} AS date) AS varchar(10)) AS responseDate,
                '' AS productName
            FROM dbo.Product_Invitations i
            LEFT JOIN dbo.EmailDeliveryAttempts ed ON ed.Kind='invitation' AND ed.EntityId=i.Invitation_ID
            LEFT JOIN dbo.Users u ON u.ID = i.Invited_By_User_ID
            INNER JOIN dbo.ProductRoles pr ON pr.Id = i.RoleId
            WHERE i.Product_ID = @ProductId
            ORDER BY i.Invited_Date DESC",
            new { ProductId = productId }, cancellationToken: cancellationToken));

        return invitations.ToList();
    }

    public async Task<IReadOnlyCollection<InvitationDto>> GetMyInvitationsAsync(int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        var invitations = await connection.QueryAsync<InvitationDto>(new CommandDefinition(@"
            SELECT
                ISNULL(ed.State,'pending') AS deliveryStatus,
                pi.Invitation_ID AS id,
                pi.Product_ID AS productId,
                pi.Invited_User_ID AS invitedUserId,
                ISNULL(pi.Invited_Email, '') AS invitedUserEmail,
                ISNULL(pi.Invited_User_Name, '') AS invitedUserName,
                pi.Invited_By_User_ID AS invitedByUserId,
                ISNULL(u.username, '') AS invitedBy,
                CAST(pi.Status AS int) AS status,
                pi.RoleId AS roleId,
                pr.Name AS roleName,
                ISNULL(CAST(CAST(pi.Invited_Date AS datetime2) AS varchar(19)), '') AS invitedDate,
                CAST(CAST(pi.Response_Date AS datetime2) AS varchar(19)) AS responseDate,
                ISNULL(p.Name, '') AS productName
            FROM dbo.Product_Invitations pi
            LEFT JOIN dbo.EmailDeliveryAttempts ed ON ed.Kind='invitation' AND ed.EntityId=pi.Invitation_ID
            LEFT JOIN dbo.Users u ON pi.Invited_By_User_ID = u.ID
            INNER JOIN dbo.Products p ON p.ID = pi.Product_ID AND p.Deleted_At IS NULL
            INNER JOIN dbo.ProductRoles pr ON pr.Id = pi.RoleId
            WHERE pi.Invited_User_ID = @UserId AND pi.Status = 0
            ORDER BY pi.Invited_Date DESC",
            new { UserId = userId }, cancellationToken: CancellationToken.None));

        return invitations.ToList();
    }

    public async Task<InvitationLookupDto?> GetInvitationByTokenAsync(string token, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<InvitationLookupDto>(new CommandDefinition(@"
            SELECT
                pi.Product_ID AS ProductId,
                ISNULL(pi.Invited_Email, '') AS Email,
                ISNULL(pi.Invited_User_Name, '') AS InvitedUserName,
                ISNULL(inviter.Username, '') AS InvitedBy,
                ISNULL(p.Name, '') AS ProductName,
                pr.Name AS RoleName,
                CASE WHEN u.ID IS NULL THEN CAST(0 AS bit) ELSE CAST(1 AS bit) END AS UserExists
            FROM dbo.Product_Invitations pi
            LEFT JOIN dbo.Users inviter ON pi.Invited_By_User_ID = inviter.ID
            LEFT JOIN dbo.Users u ON u.Mail = pi.Invited_Email AND u.Is_Delete = 0
            INNER JOIN dbo.Products p ON p.ID = pi.Product_ID AND p.Deleted_At IS NULL
            INNER JOIN dbo.ProductRoles pr ON pr.Id = pi.RoleId
            WHERE pi.Invite_Token = @Token
              AND pi.Status = 0
              AND pi.Token_Expiry > SYSUTCDATETIME()",
            new { Token = token }, cancellationToken: cancellationToken));
    }

    public async Task<InvitationProcessInfo?> GetInvitationProcessInfoAsync(int invitationId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<InvitationProcessInfo>(new CommandDefinition(@"
            SELECT
                pi.Product_ID AS ProductId,
                pi.Invited_User_ID AS InvitedUserId,
                pi.Invited_Email AS InvitedEmail,
                CAST(pi.Status AS int) AS Status,
                pi.RoleId AS RoleId,
                pr.Name AS RoleName
            FROM dbo.Product_Invitations pi
            INNER JOIN dbo.Products p ON p.ID = pi.Product_ID AND p.Deleted_At IS NULL
            INNER JOIN dbo.ProductRoles pr ON pr.Id = pi.RoleId
            WHERE pi.Invitation_ID = @Id",
            new { Id = invitationId }, cancellationToken: cancellationToken));
    }

    public async Task<InvitationCancelInfo?> GetInvitationCancelInfoAsync(int invitationId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<InvitationCancelInfo>(new CommandDefinition(@"
            SELECT CAST(pi.Status AS int) AS Status,
                   pi.Invited_By_User_ID AS InvitedByUserId,
                   pi.Product_ID AS ProductId
            FROM dbo.Product_Invitations pi
            INNER JOIN dbo.Products p ON p.ID = pi.Product_ID AND p.Deleted_At IS NULL
            WHERE pi.Invitation_ID = @Id",
            new { Id = invitationId }, cancellationToken: cancellationToken));
    }

    public async Task<int?> GetUserIdByEmailAsync(string email, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
            "SELECT ID FROM dbo.Users WHERE Mail = @Email AND Is_Delete = 0 ORDER BY ID",
            new { Email = email }, cancellationToken: cancellationToken));
    }

    public async Task<int?> GetUserIdByUsernameAsync(string username, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
            "SELECT ID FROM dbo.Users WHERE Username = @Username AND Is_Delete = 0",
            new { Username = username }, cancellationToken: cancellationToken));
    }

    /// <summary>Stores a new invitation, or refreshes and returns the pending one for the same product and email.</summary>
    public async Task<InvitationCreateResult> CreateInvitationAsync(InvitationCreateDto dto, int? invitedUserId, int invitedByUserId, string roleName, string token, DateTime tokenExpiry, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await RequireStorableInvitationAsync(connection, dto, token, cancellationToken);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync();
        if (!await ProductMembershipMutationLock.TryAcquireAsync(transaction, dto.product_id, cancellationToken))
            throw new UnauthorizedAccessException("Invitation membership mutation is busy.");
        await LockInvitedEmailAsync(transaction, dto, cancellationToken);
        await InvitationGrantGuard.RequireAsync(connection, transaction, dto.product_id, invitedByUserId, invitedUserId, roleName, cancellationToken);
        // Read before the invitation rows, in the lock order of the e-mail verification.
        var ownerUserId = await PendingInvitationBinding.FindVerifiedUserAsync(connection, transaction, invitedUserId, cancellationToken);

        var invitation = await FindPendingInvitationAsync(connection, transaction, dto, cancellationToken);
        if (invitation != null)
        {
            await InvitationGrantGuard.RequireAsync(connection, transaction, dto.product_id, invitedByUserId, invitedUserId, invitation.RoleName, cancellationToken);
            invitation.Token = await RefreshInvitationTokenAsync(connection, transaction, invitation.InvitationId, ownerUserId, token, tokenExpiry, cancellationToken);
        }
        else
        {
            var invitationId = await InsertInvitationAsync(connection, transaction, dto, ownerUserId, invitedByUserId, roleName, token, tokenExpiry, cancellationToken);
            invitation = new InvitationCreateResult { InvitationId = invitationId, Token = token, RoleName = roleName };
        }

        await transaction.CommitAsync(cancellationToken);
        return invitation;
    }

    public async Task<bool> RejectInvitationAsync(int invitationId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteAsync(new CommandDefinition($@"
            UPDATE dbo.Product_Invitations
            SET Status = 2, Response_Date = {TurkeySqlTime.Now}
            WHERE Invitation_ID = @Id AND Status = 0",
            new { Id = invitationId }, cancellationToken: cancellationToken)) > 0;
    }

    public async Task<bool> CancelInvitationAsync(int invitationId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM dbo.Product_Invitations WHERE Invitation_ID = @Id AND Status = 0",
            new { Id = invitationId }, cancellationToken: cancellationToken)) > 0;
    }

    private static Task RequireStorableInvitationAsync(DbConnection connection, InvitationCreateDto dto, string token, CancellationToken cancellationToken)
        => SqlTextStorage.RequireAsync(connection, null, cancellationToken,
            new StoredText("dbo.Users", "Mail", dto.invited_email, "Email", true),
            new StoredText("dbo.User_Profiles", "Mail", dto.invited_email, "Email", true),
            new StoredText("dbo.Product_Invitations", "Invited_Email", dto.invited_email, "Email", true),
            new StoredText("dbo.Product_Invitations", "Invited_User_Name", dto.invited_user_name ?? "", "Invited name"),
            new StoredText("dbo.Product_Invitations", "Invite_Token", token, "Invitation request"));

    /// <summary>Serializes requests for one product and email, so they cannot create two pending invitations.</summary>
    private static async Task LockInvitedEmailAsync(DbTransaction transaction, InvitationCreateDto dto, CancellationToken cancellationToken)
    {
        var invitee = dto.product_id + ":" + dto.invited_email.Trim().ToLowerInvariant();
        var resource = "TaskRite:Invitation:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(invitee)));
        if (!await transaction.LockAsync(resource, EmailLockTimeout, cancellationToken))
            throw new InvalidOperationException("Invitation request is busy.");
    }

    private static Task<InvitationCreateResult?> FindPendingInvitationAsync(DbConnection connection, DbTransaction transaction, InvitationCreateDto dto, CancellationToken cancellationToken)
    {
        var d = connection.Dialect();
        return connection.QueryFirstOrDefaultAsync<InvitationCreateResult>(new CommandDefinition($@"
            SELECT{d.Top("1")}i.Invitation_ID AS InvitationId,i.Invite_Token AS Token,pr.Name AS RoleName
            FROM dbo.Product_Invitations i JOIN dbo.ProductRoles pr ON pr.Id=i.RoleId
            WHERE i.Product_ID=@product AND i.Invited_Email=@email AND i.Status=0 ORDER BY i.Invitation_ID DESC{d.Limit("1")}{d.ForUpdate("i")}",
            new { product = dto.product_id, email = dto.invited_email.Trim() }, transaction, cancellationToken: cancellationToken));
    }

    /// <summary>A still valid token is kept, so links in emails that were already sent keep working.</summary>
    private static async Task<string> RefreshInvitationTokenAsync(DbConnection connection, DbTransaction transaction, int invitationId, int? invitedUserId, string token, DateTime tokenExpiry, CancellationToken cancellationToken)
        => await connection.ExecuteScalarAsync<string>(new CommandDefinition($@"
                UPDATE dbo.Product_Invitations SET
                  Invite_Token=CASE WHEN Token_Expiry<=SYSUTCDATETIME() OR Token_Expiry IS NULL OR Invite_Token IS NULL THEN @token ELSE Invite_Token END,
                  Token_Expiry=CASE WHEN Token_Expiry<=SYSUTCDATETIME() OR Token_Expiry IS NULL OR Invite_Token IS NULL THEN @tokenExpiry ELSE Token_Expiry END,
                  Invited_User_ID=COALESCE(@invitedUserId,Invited_User_ID)
                {connection.Dialect().Output("inserted.Invite_Token")} WHERE Invitation_ID=@id{connection.Dialect().Returning("Invite_Token")}",
            new { id = invitationId, token, tokenExpiry, invitedUserId }, transaction, cancellationToken: cancellationToken))
            ?? throw new InvalidOperationException("Invitation unavailable.");

    private static Task<int> InsertInvitationAsync(DbConnection connection, DbTransaction transaction, InvitationCreateDto dto, int? invitedUserId, int invitedByUserId, string roleName, string token, DateTime tokenExpiry, CancellationToken cancellationToken)
        => connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            INSERT INTO dbo.Product_Invitations
            (Product_ID, Invited_User_ID, Invited_Email, Invited_User_Name, Invited_By_User_ID, RoleId, Status, Invite_Token, Token_Expiry)
            VALUES (@ProductId, @InvitedUserId, @Email, @Name, @InvitedBy, @RoleId, 0, @Token, @TokenExpiry){connection.Dialect().ReturnIdentity("Invitation_ID")}",
            new
            {
                ProductId = dto.product_id,
                InvitedUserId = invitedUserId,
                Email = dto.invited_email,
                Name = string.IsNullOrWhiteSpace(dto.invited_user_name) ? "" : dto.invited_user_name,
                InvitedBy = invitedByUserId,
                RoleId = ProductRoles.GetIdOrDefault(roleName),
                Token = token,
                TokenExpiry = tokenExpiry
            }, transaction, cancellationToken: cancellationToken));
}
