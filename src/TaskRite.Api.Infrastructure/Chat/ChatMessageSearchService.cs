using Dapper;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Chat;

public sealed class ChatMessageSearchService(
    IConfiguration configuration,
    IProductAccessService productAccess,
    IWorkItemAccessService workItemAccess) : IChatMessageSearchService
{
    public const int MaxSearchResults = 100;
    public const int MaxSearchQueryLength = 200;

    private const string FileMarker = "\"type\":\"cdn_file\"";
    private const string TaskMarker = "\"type\":\"task\"";

    // What each result type adds to the search; the totals are counted without it.
    private static readonly Dictionary<string, string> KindFilters = new()
    {
        ["all"] = "",
        ["files"] = " AND m.Message LIKE @FileMarker",
        ["tasks"] = " AND m.Message LIKE @TaskMarker",
        ["messages"] = " AND m.Message NOT LIKE @FileMarker AND m.Message NOT LIKE @TaskMarker",
    };

    private readonly TaskRiteDatabase _database = TaskRiteDatabase.From(configuration);
    private readonly InstallationTimeZone _timeZone = InstallationTimeZone.From(configuration);

    public async Task<ChatResult<ChatSearchResponse>> SearchAsync(
        ChatCaller caller, ChatMessageSearchQuery query, CancellationToken cancellationToken)
    {
        var userId = caller.UserId;
        if (userId == 0)
            return ChatError.Unauthorized;
        var text = query.Q?.Trim() ?? "";
        if (text.Length > MaxSearchQueryLength)
            return ChatError.Invalid("Search text is too long.");
        var kind = (query.Kind ?? "all").Trim().ToLowerInvariant();
        if (!KindFilters.TryGetValue(kind, out var kindFilter))
            return ChatError.Invalid("Invalid result type.");
        // An empty search with no filter would list the whole history: ask for something first.
        if (text.Length == 0 && !HasFilter(query))
            return ChatSearchResponse.Empty;
        if (await CheckScopeAsync(query, userId) is { } scopeError)
            return scopeError;

        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        var username = await connection.ExecuteScalarAsync<string?>(
            "SELECT Username FROM dbo.Users WHERE ID=@userId", new { userId }) ?? "";
        var filter = BuildFilter(query, text);
        var parameters = new
        {
            query.GroupId,
            query.ProductId,
            UserId = userId,
            Pattern = $"%{EscapeLike(text)}%",
            FromUserId = query.From,
            Since = query.Since is { } since ? _timeZone.ToStored(since) : (DateTime?)null,
            Until = query.Until is { } until ? _timeZone.ToStored(_timeZone.ToWallTime(until).Date.AddDays(1)) : (DateTime?)null,
            MentionPattern = $"%@{EscapeLike(username)}%",
            FileMarker = $"%{FileMarker}%",
            TaskMarker = $"%{TaskMarker}%",
            Take = MaxSearchResults,
        };

        var counts = await connection.QuerySingleAsync<(int Messages, int Files, int Tasks)>($@"
                SELECT
                    CAST(ISNULL(SUM(CASE WHEN m.Message NOT LIKE @FileMarker AND m.Message NOT LIKE @TaskMarker THEN 1 ELSE 0 END), 0) AS int),
                    CAST(ISNULL(SUM(CASE WHEN m.Message LIKE @FileMarker THEN 1 ELSE 0 END), 0) AS int),
                    CAST(ISNULL(SUM(CASE WHEN m.Message LIKE @TaskMarker THEN 1 ELSE 0 END), 0) AS int)
                FROM dbo.ChatMessages m WHERE {filter}", parameters);
        var order = string.Equals(query.Sort, "oldest", StringComparison.OrdinalIgnoreCase) ? "m.Id ASC" : "m.Id DESC";
        var rows = await connection.QueryAsync<SearchRow>($@"
                SELECT{_database.Dialect.Top("@Take")}m.Id, m.GroupId, g.Name AS GroupName, g.IsGroup, m.UserId, u.Username, up.Name, up.Surname, up.AvatarUrl,
                    m.Message, m.SentAt, m.ReplyToMessageId
                FROM dbo.ChatMessages m
                INNER JOIN dbo.ChatGroups g ON g.Id = m.GroupId
                INNER JOIN dbo.Users u ON u.ID = m.UserId
                LEFT JOIN dbo.User_Profiles up ON up.USER_ID = u.ID
                WHERE {filter}{kindFilter}
                ORDER BY {order}{_database.Dialect.Limit("@Take")}", parameters);

        return new ChatSearchResponse(
            counts.Messages + counts.Files + counts.Tasks,
            new ChatSearchCounts(counts.Messages, counts.Files, counts.Tasks),
            rows.Select(ToResult).ToList());
    }

    private static bool HasFilter(ChatMessageSearchQuery query)
        => query.From is not null || query.MentionsMe || query.HasFile || query.HasTask || query.Since is not null;

    /// <summary>A search covers one conversation, or all of the caller's conversations in one product.</summary>
    private async Task<ChatError?> CheckScopeAsync(ChatMessageSearchQuery query, int userId)
    {
        if (query.GroupId is int groupId)
            return groupId > 0 && await workItemAccess.CanAccessChatGroupAsync(groupId, userId)
                ? null
                : ChatError.NotFound("Chat not found.");
        return query.ProductId is int productId && productId > 0 && await productAccess.HasAccessAsync(productId, userId)
            ? null
            : ChatError.Invalid("No product selected.");
    }

    // Only fixed fragments are joined here; every value is a parameter.
    private static string BuildFilter(ChatMessageSearchQuery query, string text)
    {
        var conditions = new List<string>
        {
            query.GroupId.HasValue
                ? "m.GroupId = @GroupId"
                : @"m.GroupId IN (SELECT g.Id FROM dbo.ChatGroups g INNER JOIN dbo.ChatGroupMembers gm ON gm.GroupId = g.Id AND gm.UserId = @UserId
                         WHERE g.ProductId = @ProductId AND g.IsActive = 1)",
            "m.Message NOT LIKE '%\"type\":\"group_activity\"%'",
            "m.DeletedAt IS NULL",
        };
        if (text.Length > 0)
            conditions.Add("m.Message LIKE @Pattern ESCAPE '\\'");
        if (query.From is not null)
            conditions.Add("m.UserId = @FromUserId");
        if (query.Since is not null)
            conditions.Add("m.SentAt >= @Since");
        if (query.Until is not null)
            conditions.Add("m.SentAt < @Until");
        if (query.MentionsMe)
            conditions.Add("m.Message LIKE @MentionPattern ESCAPE '\\'");
        if (query.HasFile)
            conditions.Add("m.Message LIKE @FileMarker");
        if (query.HasTask)
            conditions.Add("m.Message LIKE @TaskMarker");
        return string.Join(" AND ", conditions);
    }

    private static string EscapeLike(string value)
        => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");

    private static ChatSearchResult ToResult(SearchRow row) => new(
        row.Id.ToString(),
        row.GroupId,
        row.GroupName,
        row.IsGroup,
        row.UserId,
        row.Username,
        row.Name,
        row.Surname,
        row.AvatarUrl,
        TaskShareContent.ReferenceOnly(row.Message),
        row.SentAt,
        row.ReplyToMessageId,
        KindOf(row.Message));

    private static string KindOf(string message)
    {
        if (message.Contains(FileMarker))
            return "file";
        return message.Contains(TaskMarker) ? "task" : "message";
    }

    private sealed class SearchRow
    {
        public int Id { get; set; }
        public int GroupId { get; set; }
        public string GroupName { get; set; } = "";
        public bool IsGroup { get; set; }
        public int UserId { get; set; }
        public string Username { get; set; } = "";
        public string? Name { get; set; }
        public string? Surname { get; set; }
        public string? AvatarUrl { get; set; }
        public string Message { get; set; } = "";
        public DateTime SentAt { get; set; }
        public int? ReplyToMessageId { get; set; }
    }
}
