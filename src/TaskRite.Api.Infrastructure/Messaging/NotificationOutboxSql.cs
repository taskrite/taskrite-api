using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Messaging;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Messaging;

/// <summary>Every outbox statement runs with the same short timeout: most of them share a business transaction.</summary>
internal static class NotificationOutboxSql
{
    private const int TimeoutSeconds = 5;

    public static CommandDefinition Command(string sql, object? parameters, DbTransaction? transaction, CancellationToken cancellationToken)
        => new(sql, parameters, transaction, commandTimeout: TimeoutSeconds, cancellationToken: cancellationToken);

    /// <summary>The account that owns the product. The lock keeps the owner unchanged until the transaction ends.</summary>
    public static async Task<int> RequireProductAccountAsync(DbConnection connection, DbTransaction transaction, int productId, CancellationToken cancellationToken)
    {
        var accountId = await connection.ExecuteScalarAsync<int?>(Command(
            $"SELECT AccountId FROM dbo.Products{connection.Dialect().Hint("HOLDLOCK")}WHERE ID=@productId{connection.Dialect().ForShare()}", new { productId }, transaction, cancellationToken));
        return accountId is > 0 ? accountId.Value : throw new NotificationOutboxUnavailableException();
    }
}
