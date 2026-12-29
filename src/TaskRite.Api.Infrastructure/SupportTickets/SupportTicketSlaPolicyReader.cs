using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.SupportTickets;

internal static class SupportTicketSlaPolicyReader
{
    /// <summary>The product's active SLA targets by lower-case priority; empty when the table is not deployed yet.</summary>
    public static async Task<IReadOnlyDictionary<string, SupportTicketSlaPolicy>> ReadAsync(TaskRiteDatabase database, int productId, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = database.CreateConnection();
            var policies = await connection.QueryAsync<SupportTicketSlaPolicy>(new CommandDefinition(@"
                SELECT Priority, FirstResponseMinutes, ResolutionMinutes
                FROM SupportTicketSlaPolicies
                WHERE ProductId = @ProductId
                  AND IsActive = 1",
                new { ProductId = productId },
                cancellationToken: cancellationToken));

            return policies
                .Where(policy => !string.IsNullOrWhiteSpace(policy.Priority))
                .ToDictionary(policy => policy.Priority.Trim().ToLowerInvariant(), policy => policy);
        }
        catch (DbException ex) when (ex.IsMissingObject())
        {
            return new Dictionary<string, SupportTicketSlaPolicy>();
        }
    }
}
