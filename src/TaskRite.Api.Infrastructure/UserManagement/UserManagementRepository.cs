using System.Data.Common;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.UserManagement;
using TaskRite.Api.Application.UserManagement.Models;
using TaskRite.Api.Infrastructure.Auth;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.UserManagement;

public sealed class UserManagementRepository : IUserManagementRepository
{
    private const string UserSelectSql = @"
            SELECT
                u.ID AS Id,
                ISNULL(u.Username, '') AS Username,
                ISNULL(u.Mail, '') AS Mail,
                ISNULL(u.Name, '') AS Name,
                ISNULL(u.Surname, '') AS Surname,
                ISNULL(u.Is_Active, 0) AS IsActive,
                ISNULL(u.IsEmailVerified, 0) AS IsEmailVerified,
                ISNULL(u.Insert_Datetime, '19000101') AS InsertDatetime,
                up.Phone,
                up.Location,
                up.Description,
                up.AvatarUrl AS AvatarUrl,
                up.AvatarUrl AS ProfileImageUrl
            FROM Users u
            LEFT JOIN User_Profiles up ON up.User_ID = u.ID";

    private readonly TaskRiteDatabase _database;
    private readonly bool _enterprise;

    public UserManagementRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
        _enterprise = !DeploymentSettings.IsSaaS(configuration);
    }

    public async Task<bool> CanManageInstanceUsersAsync(int userId, CancellationToken cancellationToken = default)
    {
        if (!_enterprise)
            return false;
        await using var connection = _database.CreateConnection();
        return await EnterpriseUserManagementAccess.AllowedAsync(connection, userId, cancellationToken);
    }

    public async Task<IReadOnlyCollection<UserManagementListItemDto>> GetUsersAsync(int actorUserId, CancellationToken cancellationToken = default)
    {
        if (!_enterprise)
            return [];
        await using var connection = _database.CreateConnection();
        var users = await connection.QueryAsync<UserManagementListItemDto>(new CommandDefinition(UserSelectSql + @"
            WHERE u.Is_Delete = 0 AND " + EnterpriseUserManagementAccess.Predicate + @"
            ORDER BY u.Insert_Datetime DESC, u.ID DESC",
            new { ActorUserId = actorUserId }, cancellationToken: cancellationToken));

        return users.ToList();
    }

    public async Task<bool> UsernameExistsAsync(string username, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(1) FROM Users WHERE Username = @Username AND Is_Delete = 0",
            new { Username = username },
            cancellationToken: cancellationToken)) > 0;
    }

    public async Task<bool> EmailExistsAsync(string mail, int? exceptUserId = null, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
            SELECT COUNT(1)
            FROM Users
            WHERE Mail = @Mail
              AND Is_Delete = 0
              AND (@ExceptUserId IS NULL OR ID <> @ExceptUserId)",
            new { Mail = mail, ExceptUserId = exceptUserId },
            cancellationToken: cancellationToken)) > 0;
    }

    public async Task<UserManagementListItemDto?> GetUserByIdAsync(int userId, int actorUserId, CancellationToken cancellationToken = default)
    {
        if (!_enterprise)
            return null;
        await using var connection = _database.CreateConnection();
        return await connection.QueryFirstOrDefaultAsync<UserManagementListItemDto>(new CommandDefinition(UserSelectSql + @"
            WHERE u.ID = @Id AND u.Is_Delete = 0 AND " + EnterpriseUserManagementAccess.Predicate,
            new { Id = userId, ActorUserId = actorUserId },
            cancellationToken: cancellationToken));
    }

    public async Task<UserManagementListItemDto> CreateUserAsync(CreateUserManagementRequestDto request, string passwordHash, int actorUserId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync();

        try
        {
            await UserRegistrationTransaction.LockAsync(transaction, cancellationToken);
            await EnterpriseUserManagementAccess.RequireAsync(connection, transaction, actorUserId, _enterprise, cancellationToken);
            await UserRegistrationTransaction.LockAndCheckAsync(connection, transaction, request.Username, request.Mail, cancellationToken);
            await RequireStorableIdentityAsync(connection, transaction, request.Mail, request.Name, request.Surname, cancellationToken);
            await SqlTextStorage.RequireAsync(connection, transaction, cancellationToken,
                new StoredText("dbo.Users", "Username", request.Username, "Username"),
                new StoredText("dbo.Users", "Password", passwordHash, "Credential"));
            await SqlTextStorage.RequireAsync(connection, transaction, cancellationToken,
                new StoredText("dbo.User_Profiles", "Phone", request.Phone, "Phone"),
                new StoredText("dbo.User_Profiles", "Location", request.Location, "Location"),
                new StoredText("dbo.User_Profiles", "Description", request.Description, "Description"));

            var userId = await connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
                INSERT INTO Users
                (
                    Username, Password, Mail, Role_ID, Is_Active, Is_Delete, Insert_Datetime,
                    Name, Surname, IsEmailVerified, EmailVerificationToken, EmailVerificationTokenExpiry
                )
                VALUES
                (
                    @Username, @Password, @Mail, 1, 1, 0, {TurkeySqlTime.Now},
                    @Name, @Surname, 1, NULL, NULL
                ){_database.Dialect.ReturnIdentity("ID")}",
                new
                {
                    request.Username,
                    Password = passwordHash,
                    request.Mail,
                    request.Name,
                    request.Surname
                },
                transaction,
                cancellationToken: cancellationToken));

            await connection.ExecuteAsync(new CommandDefinition(@"
                INSERT INTO User_Profiles (User_ID, Name, Surname, Mail, Phone, Location, Description)
                VALUES (@UserId, @Name, @Surname, @Mail, @Phone, @Location, @Description)",
                new
                {
                    UserId = userId,
                    request.Name,
                    request.Surname,
                    request.Mail,
                    request.Phone,
                    request.Location,
                    request.Description
                },
                transaction,
                cancellationToken: cancellationToken));

            await connection.ExecuteAsync(new CommandDefinition($@"
                INSERT INTO Principals (Principal_Type, User_ID, Agent_ID, Display_Name, Is_Active, Insert_Datetime)
                VALUES ('USER', @UserId, NULL, @DisplayName, 1, {TurkeySqlTime.Now})",
                new
                {
                    UserId = userId,
                    DisplayName = BuildPrincipalDisplayName(request.Name, request.Surname, request.Username)
                },
                transaction,
                cancellationToken: cancellationToken));

            await transaction.CommitAsync(cancellationToken);
            return (await GetUserByIdAsync(userId, actorUserId, cancellationToken))!;
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<bool> UpdateUserAsync(int id, UpdateUserManagementRequestDto request, int actorUserId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync();

        try
        {
            await UserRegistrationTransaction.LockAsync(transaction, cancellationToken);
            await EnterpriseUserManagementAccess.RequireAsync(connection, transaction, actorUserId, _enterprise, cancellationToken);
            await UserRegistrationTransaction.RequireFreeEmailAsync(connection, transaction, request.Mail, id, cancellationToken);
            await RequireStorableIdentityAsync(connection, transaction, request.Mail, request.Name, request.Surname, cancellationToken);
            var rows = await connection.ExecuteAsync(new CommandDefinition(@"
                UPDATE Users
                SET Mail = @Mail,
                    Name = @Name,
                    Surname = @Surname
                WHERE ID = @Id AND Is_Delete = 0",
                new { Id = id, request.Mail, request.Name, request.Surname },
                transaction,
                cancellationToken: cancellationToken));

            if (rows == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                return false;
            }

            await connection.ExecuteAsync(new CommandDefinition(@"
                UPDATE User_Profiles
                SET Mail = @Mail,
                    Name = @Name,
                    Surname = @Surname
                WHERE User_ID = @Id",
                new { Id = id, request.Mail, request.Name, request.Surname },
                transaction,
                cancellationToken: cancellationToken));

            // The update above locks the user, so two requests cannot both add a principal.
            var principal = new { UserId = id, DisplayName = BuildPrincipalDisplayName(request.Name, request.Surname, null) };
            var principals = await connection.ExecuteAsync(new CommandDefinition(
                "UPDATE Principals SET Display_Name = @DisplayName WHERE User_ID = @UserId",
                principal, transaction, cancellationToken: cancellationToken));
            if (principals == 0)
            {
                await connection.ExecuteAsync(new CommandDefinition($@"
                    INSERT INTO Principals (Principal_Type, User_ID, Agent_ID, Display_Name, Is_Active, Insert_Datetime)
                    VALUES ('USER', @UserId, NULL, @DisplayName, 1, {TurkeySqlTime.Now})",
                    principal, transaction, cancellationToken: cancellationToken));
            }

            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<PasswordResetTarget?> GetPasswordResetTargetAsync(int id, int actorUserId, CancellationToken cancellationToken = default)
    {
        if (!_enterprise)
            return null;
        await using var connection = _database.CreateConnection();
        var row = await connection.QueryFirstOrDefaultAsync<PasswordResetTargetRow>(new CommandDefinition(@"
            SELECT Username, Mail, Name, Surname
            FROM Users
            WHERE ID = @Id AND Is_Delete = 0 AND " + EnterpriseUserManagementAccess.Predicate,
            new { Id = id, ActorUserId = actorUserId },
            cancellationToken: cancellationToken));

        return row == null
            ? null
            : new PasswordResetTarget(row.Username ?? "", row.Mail ?? "", $"{row.Name ?? ""} {row.Surname ?? ""}".Trim());
    }

    public async Task<bool> UpdatePasswordAsync(int id, string passwordHash, int actorUserId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginLockingTransactionAsync();
        await UserRegistrationTransaction.LockAsync(transaction, cancellationToken);
        await EnterpriseUserManagementAccess.RequireAsync(connection, transaction, actorUserId, _enterprise, cancellationToken);
        await SqlTextStorage.RequireAsync(connection, transaction, cancellationToken, new StoredText("dbo.Users", "Password", passwordHash, "Credential"));
        var rows = await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE dbo.Users SET Password=@passwordHash WHERE ID=@id AND Is_Delete=0",
            new { id, passwordHash }, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return rows > 0;
    }

    private static Task RequireStorableIdentityAsync(DbConnection connection, DbTransaction transaction, string? mail, string? name, string? surname, CancellationToken cancellationToken)
        => SqlTextStorage.RequireAsync(connection, transaction, cancellationToken,
            new StoredText("dbo.Users", "Mail", mail, "Email", true),
            new StoredText("dbo.Users", "Name", name, "Name"),
            new StoredText("dbo.Users", "Surname", surname, "Surname"),
            new StoredText("dbo.User_Profiles", "Mail", mail, "Email", true),
            new StoredText("dbo.User_Profiles", "Name", name, "Name"),
            new StoredText("dbo.User_Profiles", "Surname", surname, "Surname"),
            new StoredText("dbo.Principals", "Display_Name", (name + " " + surname).Trim(), "Display name"));

    private static string BuildPrincipalDisplayName(string? name, string? surname, string? username)
    {
        var fullName = $"{name ?? string.Empty} {surname ?? string.Empty}".Trim();
        return !string.IsNullOrWhiteSpace(fullName) ? fullName : username?.Trim() ?? string.Empty;
    }

    private sealed class PasswordResetTargetRow
    {
        public string? Username { get; set; }
        public string? Mail { get; set; }
        public string? Name { get; set; }
        public string? Surname { get; set; }
    }
}
