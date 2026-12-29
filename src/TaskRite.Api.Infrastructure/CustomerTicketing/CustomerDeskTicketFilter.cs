using Dapper;
using TaskRite.Api.Application.CustomerTicketing.Models;

namespace TaskRite.Api.Infrastructure.CustomerTicketing;

/// <summary>
/// WHERE conditions and ordering of the desk ticket list. The query must alias tickets as <c>t</c> and their
/// customer as <c>owner</c>. User input only ever becomes a parameter.
/// </summary>
internal sealed class CustomerDeskTicketFilter
{
    private const string Done = CustomerTicketingSql.DoneStatuses;

    private readonly List<string> _conditions = new();

    public CustomerDeskTicketFilter(int productId, int userId)
    {
        Parameters.Add("ProductId", productId);
        Parameters.Add("UserId", userId);
    }

    internal DynamicParameters Parameters { get; } = new();

    /// <summary>The conditions, ready to follow an existing WHERE clause.</summary>
    internal string Sql => string.Concat(_conditions.Select(condition => " AND " + condition));

    /// <summary>Limits the list to one of the desk's views; an unknown view shows the open tickets.</summary>
    public void AddView(string? view)
    {
        var condition = (view ?? "open").Trim().ToLowerInvariant() switch
        {
            "all" => null,
            "mine" => $"t.AssignedUserId = @UserId AND t.Status NOT IN {Done}",
            "unassigned" => $"t.AssignedUserId IS NULL AND t.Status NOT IN {Done}",
            "needs-reply" => "t.Status IN ('open', 'waiting-on-operations')",
            "waiting-on-customer" => "t.Status = 'waiting-on-customer'",
            "resolved" => $"t.Status IN {Done}",
            _ => $"t.Status NOT IN {Done}"
        };
        if (condition != null)
            _conditions.Add(condition);
    }

    public void AddProperties(CustomerDeskTicketQuery query)
    {
        var status = CustomerTicketRules.NormalizeStatus(query.Status);
        if (status != null)
        {
            _conditions.Add("t.Status = @Status");
            Parameters.Add("Status", status);
        }

        var priority = CustomerTicketRules.NormalizePriority(query.Priority);
        if (priority != null)
        {
            _conditions.Add("t.Priority = @Priority");
            Parameters.Add("Priority", priority);
        }

        if (query.CustomerId is > 0)
        {
            _conditions.Add("t.CustomerId = @CustomerId");
            Parameters.Add("CustomerId", query.CustomerId.Value);
        }

        if (query.AssignedUserId is > 0)
        {
            _conditions.Add("t.AssignedUserId = @AssignedUserId");
            Parameters.Add("AssignedUserId", query.AssignedUserId.Value);
        }
    }

    /// <summary>Searches texts, customer and messages, plus the ticket id and (when given) the public code.</summary>
    public void AddSearch(string search, string? publicCode)
    {
        Parameters.Add("Search", CustomerTicketingSql.ContainsPattern(search));
        Parameters.Add("SearchId", int.TryParse(search.TrimStart('#'), out var id) && id > 0 ? id : 0);
        var codeClause = "";
        if (publicCode != null)
        {
            Parameters.Add("SearchCode", publicCode);
            codeClause = "(t.PublicCode = @SearchCode) OR ";
        }
        _conditions.Add(@"(
                " + codeClause + @"(@SearchId > 0 AND t.Id = @SearchId)
                OR t.Subject LIKE @Search ESCAPE '\'
                OR t.Description LIKE @Search ESCAPE '\'
                OR owner.CompanyName LIKE @Search ESCAPE '\'
                OR owner.ContactName LIKE @Search ESCAPE '\'
                OR owner.ContactEmail LIKE @Search ESCAPE '\'
                OR EXISTS (
                    SELECT 1 FROM CustomerTicketMessages sm
                    WHERE sm.TicketId = t.Id AND sm.IsDeleted = 0 AND sm.MessageBody LIKE @Search ESCAPE '\'
                )
            )");
    }

    public static string OrderBy(string? sort) => (sort ?? "recent").Trim().ToLowerInvariant() switch
    {
        "oldest" => "COALESCE(t.LastMessageAt, t.CreatedAt) ASC, t.Id ASC",
        "priority" => "CASE t.Priority WHEN 'critical' THEN 0 WHEN 'high' THEN 1 WHEN 'medium' THEN 2 ELSE 3 END ASC, COALESCE(t.LastMessageAt, t.CreatedAt) DESC, t.Id DESC",
        _ => "COALESCE(t.LastMessageAt, t.CreatedAt) DESC, t.Id DESC"
    };
}
