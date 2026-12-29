using System.Data.Common;
using Dapper;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Cdn;

public sealed class PrivateImageRepository(IConfiguration configuration) : IPrivateImageRepository
{
    private bool IsSaas => DeploymentSettings.IsSaaS(configuration);

    /// <summary>In SaaS the viewer must also belong to the active account that owns product <c>p</c>.</summary>
    private string ViewerAccountPredicate => IsSaas ? @" AND EXISTS(SELECT 1 FROM dbo.AccountUsers au JOIN dbo.Accounts a ON a.Id=au.AccountId
        WHERE au.AccountId=p.AccountId AND au.UserId=@UserId AND au.IsDeleted=0 AND a.Status='active')" : "";

    /// <summary>In SaaS the avatar's owner must belong to the account of product <c>p</c> too.</summary>
    private string OwnerAccountPredicate => IsSaas
        ? " AND EXISTS(SELECT 1 FROM dbo.AccountUsers targetAu WHERE targetAu.AccountId=p.AccountId AND targetAu.UserId=up.User_ID AND targetAu.IsDeleted=0)"
        : "";

    public async Task<AuthorizedPrivateImage?> ProductLogoAsync(int productId, int userId, CancellationToken token)
    {
        if (productId <= 0 || userId <= 0)
            return null;
        await using var connection = TaskRiteDatabase.From(configuration).CreateConnection();
        var value = await connection.ExecuteScalarAsync<string?>(new CommandDefinition(@"
            SELECT p.ProductImageUrl FROM dbo.Products p JOIN dbo.Users viewer ON viewer.ID=@UserId
            WHERE p.ID=@productId AND viewer.Is_Active=1 AND viewer.Is_Delete=0 AND "
            + ProductMembershipAccess.EligibleMemberPredicate + ViewerAccountPredicate, new { productId, UserId = userId }, cancellationToken: token));
        return string.IsNullOrEmpty(value) ? null : new AuthorizedPrivateImage(value, value);
    }

    /// <summary>An avatar is visible to active users who share a product with its owner.</summary>
    public async Task<AuthorizedPrivateImage?> AvatarAsync(string publicPath, int userId, CancellationToken token)
    {
        if (userId <= 0)
            return null;
        await using var connection = TaskRiteDatabase.From(configuration).CreateConnection();
        var target = await connection.ExecuteScalarAsync<int?>(new CommandDefinition(@"
            SELECT up.User_ID FROM dbo.User_Profiles up JOIN dbo.Users target ON target.ID=up.User_ID
            JOIN dbo.Users viewer ON viewer.ID=@UserId AND viewer.Is_Active=1 AND viewer.Is_Delete=0
            WHERE up.AvatarUrl=@publicPath AND target.Is_Active=1 AND target.Is_Delete=0 AND EXISTS(
                SELECT 1 FROM dbo.Products p WHERE " + ProductMembershipAccess.EligibleMemberPredicate + " AND "
                + ProductMembershipAccess.EligibleMemberPredicate.Replace("@UserId", "up.User_ID") + ViewerAccountPredicate + OwnerAccountPredicate + ")",
            new { publicPath, UserId = userId }, cancellationToken: token));
        if (!target.HasValue)
            return null;

        var fileName = Path.GetFileName(publicPath);
        var reference = await FindStorageReferenceAsync(connection, publicPath, target.Value, token);
        return new AuthorizedPrivateImage(reference ?? fileName, fileName);
    }

    /// <summary>Where the avatar is stored; null when it is a local file named like its public path.</summary>
    private static Task<string?> FindStorageReferenceAsync(DbConnection connection, string publicPath, int target, CancellationToken token)
        => connection.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT StorageReference FROM dbo.PrivateAvatarObjects WHERE PublicPath=@publicPath AND UserId=@target", new { publicPath, target }, cancellationToken: token));
}
