using System.Data.Common;
using System.Text.Json;
using Dapper;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Billing;

/// <summary>
/// The one account that owns every product of an Enterprise installation. Calls, receipts and the outbox are scoped to
/// an account; Enterprise has no companies, so it has no <c>AccountUsers</c> rows and no subscription for this account.
/// SaaS never creates an account of this type.
/// </summary>
internal static class InstallationAccount
{
    private const string AccountType = "Installation";
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);

    /// <summary>@UserId belongs to the account. Everybody belongs to the installation account: product membership decides there.</summary>
    /// <param name="accountId">SQL expression of the account id. Never user input.</param>
    public static string MemberPredicate(string accountId) => $"""
        (EXISTS(SELECT 1 FROM dbo.AccountUsers accountMember
            WHERE accountMember.AccountId={accountId} AND accountMember.UserId=@UserId AND accountMember.IsDeleted=0)
         OR EXISTS(SELECT 1 FROM dbo.Accounts installation
            WHERE installation.Id={accountId} AND installation.DeploymentType='{AccountType}'))
        """;

    /// <summary>Returns the installation account and creates it on first use.</summary>
    public static async Task<int> EnsureAsync(DbConnection connection, DbTransaction transaction, int ownerUserId, CancellationToken cancellationToken)
    {
        if (await FindAsync(connection, transaction, cancellationToken) is { } existing)
            return existing;

        if (!await transaction.LockAsync("TaskRite:InstallationAccount", LockTimeout, cancellationToken))
            throw new InvalidOperationException("The installation account is being created by another request.");
        return await FindAsync(connection, transaction, cancellationToken)
            ?? await connection.ExecuteScalarAsync<int>(new CommandDefinition($"""
                INSERT INTO dbo.Accounts(Name,Slug,OwnerUserId,DeploymentType,Status)
                VALUES('TaskRite','taskrite-installation',@ownerUserId,@AccountType,'active'){connection.Dialect().ReturnIdentity()}
                """, new { ownerUserId, AccountType }, transaction, cancellationToken: cancellationToken));
    }

    /// <summary>Gives products without an account to the installation account. Enterprise only.</summary>
    /// <returns>The number of products that had no account.</returns>
    public static async Task<int> AdoptProductsAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var d = connection.Dialect();
        var ownerUserId = await connection.ExecuteScalarAsync<int?>(new CommandDefinition($"""
            SELECT {d.Top("1")} u.ID FROM dbo.Products p JOIN dbo.Users u ON u.ID=p.Owner_User_ID
            WHERE p.AccountId IS NULL ORDER BY p.ID {d.Limit("1")}
            """, transaction: transaction, cancellationToken: cancellationToken));
        if (ownerUserId is null)
            return 0;

        var accountId = await EnsureAsync(connection, transaction, ownerUserId.Value, cancellationToken);
        // File deletion compares the account of its jobs and legal holds with the product, so they move together.
        var adopted = (await connection.QueryAsync<int>(new CommandDefinition(
            $"SELECT ID FROM dbo.Products{d.Hint("UPDLOCK,HOLDLOCK")}WHERE AccountId IS NULL{d.ForUpdate()}",
            transaction: transaction, cancellationToken: cancellationToken))).ToArray();
        var adoptedIds = $"(SELECT value FROM {d.JsonNumbers("@products")} AS adopted)";
        await connection.ExecuteAsync(new CommandDefinition($"""
            UPDATE dbo.Products SET AccountId=@accountId WHERE ID IN {adoptedIds};
            UPDATE dbo.CdnObjectDeletionJobs SET AccountId=@accountId WHERE AccountId IS NULL AND ProductId IN {adoptedIds};
            UPDATE dbo.CdnObjectDeletionLegalHolds SET AccountId=@accountId WHERE AccountId IS NULL AND ProductId IN {adoptedIds};
            """, new { accountId, products = JsonSerializer.Serialize(adopted) }, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return adopted.Length;
    }

    private static Task<int?> FindAsync(DbConnection connection, DbTransaction transaction, CancellationToken cancellationToken)
        => connection.ExecuteScalarAsync<int?>(new CommandDefinition(
            "SELECT MIN(Id) FROM dbo.Accounts WHERE DeploymentType=@AccountType",
            new { AccountType }, transaction, cancellationToken: cancellationToken));
}
