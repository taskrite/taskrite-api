using System.Data.Common;
using Dapper;

namespace TaskRite.Api.Infrastructure.Products;

/// <summary>What a member was given inside one product: personal permissions, GitLab permissions and department places.</summary>
internal static class ProductMemberGrants
{
    /// <summary>Call inside the transaction that ends or restarts the membership, so that nothing survives a removal.</summary>
    public static Task RemoveAsync(DbConnection connection, DbTransaction transaction, int productId, int userId, CancellationToken cancellationToken)
        => connection.ExecuteAsync(new CommandDefinition(@"
            DELETE FROM dbo.Product_User_Permissions WHERE Product_ID = @ProductId AND User_ID = @UserId;
            DELETE FROM dbo.GitLab_User_Permissions WHERE Product_ID = @ProductId AND User_ID = @UserId;
            UPDATE dbo.Department_Users SET Is_Deleted = 1
            WHERE User_ID = @UserId AND Department_ID IN (SELECT d.ID FROM dbo.Departments d WHERE d.Product_ID = @ProductId);",
            new { ProductId = productId, UserId = userId }, transaction, cancellationToken: cancellationToken));
}
