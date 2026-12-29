namespace TaskRite.Api.Infrastructure.CustomerTicketing;

/// <summary>SQL fragments shared by the operations desk and the customer portal.</summary>
internal static class CustomerTicketingSql
{
    /// <summary>Statuses of a finished ticket, for use after IN or NOT IN.</summary>
    public const string DoneStatuses = "('resolved', 'closed')";

    // Operations replies show the author's real name from User_Profiles (Name + Surname) instead of the
    // login name from the auth claims; the stored SenderName stays as the fallback when no profile exists.
    private const string ProfileFullName = "NULLIF(LTRIM(RTRIM(CONCAT(up.Name, ' ', up.Surname))), '')";

    /// <summary>Profile name of the acting user (@UserId), or NULL when the profile has no name.</summary>
    public const string OperatorProfileNameForUser =
        "(SELECT " + ProfileFullName + " FROM User_Profiles up WHERE up.User_ID = @UserId ORDER BY up.ID OFFSET 0 ROWS FETCH NEXT 1 ROWS ONLY)";

    /// <summary>SenderName column for reads; the message table must be aliased as <c>m</c>.</summary>
    public const string MessageSenderName =
        "COALESCE(CASE WHEN m.SenderType = 'operations' THEN (SELECT " + ProfileFullName
        + " FROM User_Profiles up WHERE up.User_ID = m.CreatedBy ORDER BY up.ID OFFSET 0 ROWS FETCH NEXT 1 ROWS ONLY) END, m.SenderName) AS SenderName";

    public const string CustomerProjection = @"
        SELECT
            c.Id,
            c.ProductId,
            c.CompanyName,
            c.ContactName,
            c.ContactEmail,
            c.ContactPhone,
            c.Notes,
            c.AccessKeyHash,
            c.IsActive,
            c.CreatedAt,
            (
                SELECT COUNT(1)
                FROM CustomerTickets t
                WHERE t.CustomerId = c.Id AND t.ProductId = c.ProductId AND t.IsDeleted = 0
            ) AS TotalTicketCount,
            (
                SELECT COUNT(1)
                FROM CustomerTickets t
                WHERE t.CustomerId = c.Id AND t.ProductId = c.ProductId
                  AND t.IsDeleted = 0
                  AND t.Status NOT IN ('resolved', 'closed')
            ) AS OpenTicketCount,
            (
                SELECT MAX(m.CreatedAt)
                FROM CustomerTicketMessages m
                INNER JOIN CustomerTickets t ON t.Id = m.TicketId AND t.IsDeleted = 0
                WHERE t.CustomerId = c.Id AND t.ProductId = c.ProductId
            ) AS LastMessageAt
        FROM CustomerTicketCustomers c
        WHERE c.ProductId = @ProductId
          AND c.IsDeleted = 0";

    public const string TicketProjection = @"
        SELECT
            t.Id,
            t.CustomerId,
            t.Subject,
            t.Description,
            t.Status,
            t.Priority,
            t.CreatedAt,
            t.UpdatedAt,
            t.LastMessageAt,
            t.UnreadForOperationsCount,
            t.UnreadForCustomerCount,
            (
                SELECT COUNT(1)
                FROM CustomerTicketMessages m
                WHERE m.TicketId = t.Id AND m.IsDeleted = 0
            ) AS MessageCount
        FROM CustomerTickets t
        WHERE t.ProductId = @ProductId
          AND EXISTS (SELECT 1 FROM CustomerTicketCustomers owner WHERE owner.Id=t.CustomerId AND owner.ProductId=t.ProductId)
          AND t.IsDeleted = 0";

    /// <summary>
    /// Sorts the rows of a projection by their last message, those without one at the end.
    /// <paramref name="firstColumns"/>, for example <c>x.IsActive DESC, </c>, go before that.
    /// </summary>
    public static string NewestFirst(string projection, string firstColumns = "")
        => $"SELECT x.* FROM ({projection}) x ORDER BY {firstColumns}CASE WHEN x.LastMessageAt IS NULL THEN 1 ELSE 0 END, x.LastMessageAt DESC, x.CreatedAt DESC, x.Id DESC";

    /// <summary>
    /// The ticket as its customer may see it: message count and last activity ignore internal notes, which only the
    /// operations team reads.
    /// </summary>
    public static string PortalTicketProjection => TicketProjection.Replace(
        "m.TicketId = t.Id AND m.IsDeleted = 0",
        "m.TicketId = t.Id AND m.IsDeleted = 0 AND m.IsInternal = 0", StringComparison.Ordinal)
        .Replace("t.LastMessageAt,", "(SELECT MAX(publicMessage.CreatedAt) FROM CustomerTicketMessages publicMessage WHERE publicMessage.TicketId=t.Id AND publicMessage.IsDeleted=0 AND publicMessage.IsInternal=0) AS LastMessageAt,", StringComparison.Ordinal);

    /// <summary>Value of a "contains" search with LIKE ... ESCAPE '\'; the text itself never acts as a wildcard.</summary>
    public static string ContainsPattern(string search)
        => "%" + search.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[") + "%";
}
