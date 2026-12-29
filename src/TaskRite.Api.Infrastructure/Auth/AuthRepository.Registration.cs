using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Auth.Models;
using TaskRite.Api.Application.Products;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Products;

namespace TaskRite.Api.Infrastructure.Auth;

// Self-service registration: user, account and optional first workspace in one transaction.
public sealed partial class AuthRepository
{
    public async Task<RegisterResponse> RegisterSelfServeAccountAsync(
        RegisterRequest request,
        string passwordHash,
        string accountSlug,
        string emailVerificationToken,
        DateTime emailVerificationTokenExpiry,
        CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        try
        {
            await SqlTextStorage.UserAsync(connection, transaction, request.Username, request.Name, request.Surname, request.Email, passwordHash, cancellationToken);
            await SqlTextStorage.RequireAsync(connection, transaction, cancellationToken,
                new StoredText("dbo.Users", "EmailVerificationToken", emailVerificationToken, "Verification request"),
                new StoredText("dbo.Accounts", "Name", request.AccountName, "Account name"), new StoredText("dbo.Accounts", "Slug", accountSlug, "Account identifier"));
            if (!string.IsNullOrWhiteSpace(request.WorkspaceName))
                await ProductNameStorage.ValidateAsync(connection, transaction, request.WorkspaceName, cancellationToken);
            await UserRegistrationTransaction.LockAndCheckAsync(connection, transaction, request.Username, request.Email, cancellationToken);

            var slug = await FindFreeAccountSlugAsync(connection, transaction, accountSlug, cancellationToken);
            var userId = await InsertUserAsync(connection, transaction, request, passwordHash, emailVerificationToken, emailVerificationTokenExpiry, cancellationToken);
            var accountId = await InsertAccountAsync(connection, transaction, request.AccountName, slug, userId, cancellationToken);
            var productId = string.IsNullOrWhiteSpace(request.WorkspaceName)
                ? 0
                : await InsertFirstWorkspaceAsync(connection, transaction, request.WorkspaceName, userId, accountId, cancellationToken);

            var response = new RegisterResponse { UserId = userId, AccountId = accountId, ProductId = productId };
            await transaction.CommitAsync(cancellationToken);
            return response;
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    private static async Task<string> FindFreeAccountSlugAsync(DbConnection connection, DbTransaction transaction, string accountSlug, CancellationToken cancellationToken)
    {
        var slug = accountSlug;
        var suffix = 2;
        while (await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(1) FROM dbo.Accounts WHERE Slug = @Slug",
            new { Slug = slug }, transaction, cancellationToken: cancellationToken)) > 0)
        {
            slug = $"{accountSlug}-{suffix++}";
        }

        return slug;
    }

    /// <summary>Inserts the unverified user with the profile and principal rows every user needs.</summary>
    private static async Task<int> InsertUserAsync(
        DbConnection connection,
        DbTransaction transaction,
        RegisterRequest request,
        string passwordHash,
        string emailVerificationToken,
        DateTime emailVerificationTokenExpiry,
        CancellationToken cancellationToken)
    {
        var userId = await connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            INSERT INTO dbo.Users
            (Username, Password, Mail, Role_ID, Is_Active, Is_Delete, Insert_Datetime, Name, Surname, IsEmailVerified, EmailVerificationToken, EmailVerificationTokenExpiry)
            VALUES
            (@Username, @Password, @Email, 1, 1, 0, {TurkeySqlTime.Now}, @Name, @Surname, 0, @EmailVerificationToken, @EmailVerificationTokenExpiry){connection.Dialect().ReturnIdentity("ID")}",
            new
            {
                request.Username,
                Password = passwordHash,
                request.Email,
                request.Name,
                request.Surname,
                EmailVerificationToken = emailVerificationToken,
                EmailVerificationTokenExpiry = emailVerificationTokenExpiry
            }, transaction, cancellationToken: cancellationToken));

        await connection.ExecuteAsync(new CommandDefinition(@"
            INSERT INTO dbo.User_Profiles (User_ID, Name, Surname, Mail)
            VALUES (@UserId, @Name, @Surname, @Email)",
            new { UserId = userId, request.Name, request.Surname, request.Email }, transaction, cancellationToken: cancellationToken));

        var displayName = string.Join(' ', new[] { request.Name, request.Surname }.Where(part => !string.IsNullOrWhiteSpace(part))).Trim();
        await connection.ExecuteAsync(new CommandDefinition($@"
            INSERT INTO dbo.Principals (Principal_Type, User_ID, Agent_ID, Display_Name, Is_Active, Insert_Datetime)
            VALUES ('USER', @UserId, NULL, @DisplayName, 1, {TurkeySqlTime.Now})",
            new { UserId = userId, DisplayName = displayName.Length > 0 ? displayName : request.Username }, transaction, cancellationToken: cancellationToken));

        return userId;
    }

    /// <summary>Inserts the account, its owner membership and the free subscription.</summary>
    private static async Task<int> InsertAccountAsync(DbConnection connection, DbTransaction transaction, string name, string slug, int ownerUserId, CancellationToken cancellationToken)
    {
        var accountId = await connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            INSERT INTO dbo.Accounts (Name, Slug, OwnerUserId, DeploymentType, Status)
            VALUES (@Name, @Slug, @OwnerUserId, 'SaaS', 'active'){connection.Dialect().ReturnIdentity()}",
            new { Name = name, Slug = slug, OwnerUserId = ownerUserId }, transaction, cancellationToken: cancellationToken));

        await connection.ExecuteAsync(new CommandDefinition(@"
            INSERT INTO dbo.AccountUsers (AccountId, UserId, Role)
            VALUES (@AccountId, @UserId, 'owner')",
            new { AccountId = accountId, UserId = ownerUserId }, transaction, cancellationToken: cancellationToken));

        var planId = await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
            "SELECT Id FROM dbo.Plans WHERE Code = 'free'",
            transaction: transaction, cancellationToken: cancellationToken));

        if (!planId.HasValue)
        {
            throw new InvalidOperationException("Free plan is not configured. Run the database migrator first.");
        }

        await connection.ExecuteAsync(new CommandDefinition(@"
            INSERT INTO dbo.Subscriptions (AccountId, PlanId, Status)
            VALUES (@AccountId, @PlanId, 'active')",
            new { AccountId = accountId, PlanId = planId.Value }, transaction, cancellationToken: cancellationToken));

        return accountId;
    }

    private static async Task<int> InsertFirstWorkspaceAsync(DbConnection connection, DbTransaction transaction, string name, int userId, int accountId, CancellationToken cancellationToken)
    {
        var productId = await connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            INSERT INTO dbo.Products (Name, Description, Owner_User_ID, Manager_User_ID, Status, AccountId)
            VALUES (@Name, '', @UserId, @UserId, 1, @AccountId){connection.Dialect().ReturnIdentity("ID")}",
            new { Name = name, UserId = userId, AccountId = accountId }, transaction, cancellationToken: cancellationToken));

        await SeedDefaultProductColumnsAsync(connection, transaction, productId, cancellationToken);

        await connection.ExecuteAsync(new CommandDefinition(@"
            INSERT INTO dbo.Product_Users (Product_ID, User_ID, IS_DELETED, RoleId, Status)
            VALUES (@ProductId, @UserId, 0, @RoleId, 1)",
            new { ProductId = productId, UserId = userId, RoleId = ProductRoles.InitialOwnerRoleId }, transaction, cancellationToken: cancellationToken));

        return productId;
    }

    private static async Task SeedDefaultProductColumnsAsync(DbConnection connection, DbTransaction transaction, int productId, CancellationToken cancellationToken)
    {
        await connection.ExecuteAsync(new CommandDefinition($@"
            INSERT INTO dbo.ProductColumns
                (ProductId, ColumnName, ColumnLabel, ColumnOrder, Icon, Color, Status, IsDefault, CreatedAt, IsDeleted)
            VALUES
                (@ProductId, 'todo', 'Todo', 0, N'📋', 'blue', 'todo', 1, {TurkeySqlTime.Now}, 0),
                (@ProductId, 'inprogress', 'In Progress', 1, N'⏳', 'purple', 'inprogress', 1, {TurkeySqlTime.Now}, 0),
                (@ProductId, 'review', 'Review', 2, N'👀', 'yellow', 'review', 1, {TurkeySqlTime.Now}, 0),
                (@ProductId, 'done', 'Done', 3, N'✅', 'green', 'done', 1, {TurkeySqlTime.Now}, 0);",
            new { ProductId = productId },
            transaction,
            cancellationToken: cancellationToken));
    }
}
