using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.CustomerTicketing;
using TaskRite.Api.Application.CustomerTicketing.Models;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.CustomerTicketing;

/// <summary>Reads and assigns the public ticket codes and the product's reference prefix.</summary>
internal static class CustomerTicketReferenceStore
{
    private const int MaxCodeAttempts = 5;

    public static async Task<string> ReadPrefixAsync(DbConnection connection, int productId, DbTransaction? transaction, CancellationToken cancellationToken)
    {
        var prefix = await connection.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT TicketPrefix FROM dbo.CustomerTicketSettings WHERE ProductId = @ProductId",
            new { ProductId = productId }, transaction: transaction, cancellationToken: cancellationToken));
        return CustomerTicketReference.NormalizePrefix(prefix) ?? CustomerTicketReference.DefaultPrefix;
    }

    /// <summary>Sets the customer-facing reference of one ticket when it has a public code.</summary>
    public static Task PopulateReferenceAsync(DbConnection connection, int productId, CustomerTicketDetailDto ticket, DbTransaction? transaction, CancellationToken cancellationToken)
        => PopulateReferencesAsync(connection, productId, new[] { ticket }, item => item.Id, (item, reference) => item.Reference = reference, transaction, cancellationToken);

    /// <summary>Sets the customer-facing reference on every item that has a public code.</summary>
    public static async Task PopulateReferencesAsync<T>(
        DbConnection connection,
        int productId,
        IReadOnlyCollection<T> items,
        Func<T, int> idOf,
        Action<T, string> assign,
        DbTransaction? transaction,
        CancellationToken cancellationToken)
    {
        if (items.Count == 0)
            return;
        var prefix = await ReadPrefixAsync(connection, productId, transaction, cancellationToken);
        var codes = (await connection.QueryAsync<ReferenceCodeRow>(new CommandDefinition(@"
            SELECT Id, PublicCode FROM dbo.CustomerTickets
            WHERE Id IN @Ids AND ProductId = @ProductId AND PublicCode IS NOT NULL",
            new { Ids = items.Select(idOf).Distinct().ToArray(), ProductId = productId },
            transaction: transaction, cancellationToken: cancellationToken)))
            .ToDictionary(row => row.Id, row => row.PublicCode.Trim());

        foreach (var item in items)
        {
            if (codes.TryGetValue(idOf(item), out var code))
                assign(item, CustomerTicketReference.Format(prefix, code));
        }
    }

    /// <summary>Gives a new ticket its random public code.</summary>
    public static async Task AssignPublicCodeAsync(DbConnection connection, int ticketId, DbTransaction transaction, CancellationToken cancellationToken)
    {
        // 40 random bits: a collision is practically impossible, but never silently accept one.
        for (var attempt = 0; attempt < MaxCodeAttempts; attempt++)
        {
            var assigned = await connection.ExecuteAsync(new CommandDefinition($@"
                UPDATE dbo.CustomerTickets
                SET PublicCode = @Code
                WHERE Id = @TicketId
                  AND PublicCode IS NULL
                  AND NOT EXISTS (SELECT 1 FROM dbo.CustomerTickets{connection.Dialect().Hint("UPDLOCK,HOLDLOCK")}WHERE PublicCode = @Code)",
                new { TicketId = ticketId, Code = CustomerTicketReference.NewCode() },
                transaction: transaction, cancellationToken: cancellationToken));
            if (assigned > 0)
                return;
        }

        throw new InvalidOperationException("Could not allocate a unique customer ticket reference.");
    }
}

internal sealed class ReferenceCodeRow
{
    public int Id { get; set; }
    public string PublicCode { get; set; } = "";
}
