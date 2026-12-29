using System.Data;
using Dapper;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.SupportTickets;

/// <summary>
/// One authorized materialization for summary, filtered count and globally ordered page. The statements belong into one
/// command: PostgreSQL then runs them as one transaction, so the temporary table is gone after an error too.
/// </summary>
public static class SupportTicketQueueSql
{
    public static string Build(SqlDialect dialect, SupportTicketListQuery query, string authorizedWhere, DynamicParameters parameters)
    {
        parameters.Add("Now", query.Now, DbType.DateTime2);
        parameters.Add("TodayStart", query.TodayStart, DbType.DateTime2);
        parameters.Add("TodayEnd", query.TodayEnd, DbType.DateTime2);
        authorizedWhere += SearchFilter(query.Search, parameters);
        var slaTargets = SlaTargetRows(query.Policies, parameters);
        var scope = ScopePredicate(query.Scope);
        var order = OrderBy(query.Sort);
        var lastAgentResponseAt = InteractiveTicketSlaSql.FirstResponseAt.Replace("MIN(r.Created_At)", "MAX(r.Created_At)", StringComparison.Ordinal);
        // Round(elapsed*100/target) >= 85 iff integer elapsed*200 > target*169.
        // Then round elapsed using ties-to-even, by comparing full-precision timestamps.
        const string threshold = "(CAST(ResolutionMinutes AS bigint)*169/200+1)";
        var progressBoundary = dialect.DateAdd("second", "-30", dialect.DateAdd("minute", $"CAST({threshold} AS int)", "Created_At"));
        var firstRiskAt = dialect.DateAdd("minute", "-(CASE WHEN FirstMinutes/4>15 THEN FirstMinutes/4 ELSE 15 END)", "FirstDueAt");
        var isPostgreSql = dialect.Provider == DatabaseProvider.PostgreSql;
        var queue = isPostgreSql ? "SupportQueue" : "#SupportQueue";
        var newQueue = isPostgreSql ? "TEMPORARY SupportQueue" : queue;
        return $@"
            WITH Source AS (
                SELECT st.ID, st.Created_At, st.Updated_At, st.Completed_At, st.Created_By, st.Assigned_To, st.To_Department,
                    LOWER(LTRIM(RTRIM(st.Status))) Status, LOWER(LTRIM(RTRIM(st.Priority))) Priority,
                    COALESCE(p.FirstMinutes,@DefaultFirst) FirstMinutes, COALESCE(p.ResolutionMinutes,@DefaultResolution) ResolutionMinutes,
                    {InteractiveTicketSlaSql.FirstResponseAt} FirstResponseAt, {lastAgentResponseAt} LastAgentResponseAt,
                    (SELECT MAX(r.Created_At) FROM Support_Ticket_Responses r WHERE r.Ticket_ID=st.ID AND r.Created_By IS NOT NULL
                      AND r.Is_Deleted=0 AND CHARINDEX('[[INTERNAL_NOTE]]',ISNULL(r.Content,'') COLLATE Latin1_General_100_CI_AS)=0 AND (r.Created_By=st.Created_By OR EXISTS (
                        SELECT 1 FROM Support_Ticket_History h WHERE h.Ticket_ID=st.ID AND h.Action_Type='response_added'
                          AND h.New_Value=CAST(r.ID AS varchar(32)) AND h.Actor_User_ID=r.Created_By AND h.Field_Changed='public_requester_response'))) LastRequesterResponseAt
                FROM dbo.Support_Tickets_Interactive st
                LEFT JOIN (VALUES {slaTargets}) p(Priority,FirstMinutes,ResolutionMinutes) ON p.Priority=LOWER(LTRIM(RTRIM(st.Priority)))
                {authorizedWhere}
            ), Deadlines AS (
                SELECT *, CASE WHEN Status IN ('resolved','closed','completed') THEN 0 ELSE 1 END IsActive,
                    {dialect.DateAdd("minute", "FirstMinutes", "Created_At")} FirstDueAt, {dialect.DateAdd("minute", "ResolutionMinutes", "Created_At")} ResolutionDueAt,
                    CASE WHEN Status NOT IN ('resolved','closed','completed') OR Status IS NULL THEN @Now WHEN Completed_At>=Created_At THEN Completed_At END Endpoint
                FROM Source
            ), Flags AS (
                SELECT *, CASE WHEN IsActive=0 AND (Completed_At IS NULL OR Completed_At<Created_At) THEN 1 ELSE 0 END IsUnverifiable,
                    CASE WHEN COALESCE(FirstResponseAt,Endpoint)>FirstDueAt OR Endpoint>ResolutionDueAt THEN 1 ELSE 0 END IsBreached,
                    CASE WHEN ResolutionMinutes<=0 OR ({threshold}%2=0 AND Endpoint>={progressBoundary})
                        OR ({threshold}%2=1 AND Endpoint>{progressBoundary}) THEN 1 ELSE 0 END ProgressAtRisk
                FROM Deadlines
            )
            SELECT ID,Created_At,Updated_At,Completed_At,Created_By,Assigned_To,To_Department,Status,Priority,IsActive,IsBreached,IsUnverifiable,ResolutionDueAt,FirstResponseAt,
                CASE WHEN IsActive=1 AND (LastAgentResponseAt IS NULL OR LastRequesterResponseAt>LastAgentResponseAt) THEN 1 ELSE 0 END AwaitingResponse,
                CASE WHEN IsActive=1 AND (IsBreached=1 OR ProgressAtRisk=1 OR
                    (FirstResponseAt IS NULL AND @Now>={firstRiskAt})) THEN 1 ELSE 0 END ActiveRisk
            INTO {newQueue} FROM Flags;

            SELECT COUNT(*) TotalCount, COALESCE(SUM(CASE WHEN {scope} THEN 1 ELSE 0 END),0) FilteredCount,
                COALESCE(SUM(IsActive),0) ""open"", COALESCE(SUM(AwaitingResponse),0) AwaitingResponse,
                COALESCE(SUM(ActiveRisk),0) SlaAtRisk, COALESCE(SUM(IsUnverifiable),0) UnverifiableSla,
                COALESCE(SUM(CASE WHEN IsActive=0 AND IsUnverifiable=0 AND Completed_At>=@TodayStart AND Completed_At<@TodayEnd THEN 1 ELSE 0 END),0) ResolvedToday,
                COALESCE(SUM(CASE WHEN Assigned_To=@UserId THEN 1 ELSE 0 END),0) AssignedToMe,
                COALESCE(SUM(CASE WHEN Assigned_To IS NULL THEN 1 ELSE 0 END),0) Unassigned, @Now EvaluatedAt
            FROM {queue} q;

            WITH PageIds AS (SELECT q.* FROM {queue} q WHERE {scope}
                ORDER BY {order} OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY)
            SELECT st.ID Id,st.Title,st.Description,st.Status,st.Priority,st.From_Department FromDepartmentId,st.To_Department ToDepartmentId,
                fd.Name FromDepartment,td.Name ToDepartment,st.Created_By CreatedById,st.Assigned_To AssignedToId,
                st.Created_At CreatedAt,st.Updated_At UpdatedAt,st.Completed_At CompletedAt,
                q.FirstResponseAt FirstOperationalResponseAt,
                CONCAT(up.Name,' ',up.Surname) FromUserName,up.AvatarUrl CreatedByAvatarUrl,
                CONCAT(aup.Name,' ',aup.Surname) AssignedUserName,aup.AvatarUrl AssignedUserAvatarUrl,
                (SELECT COUNT(*) FROM Support_Ticket_Responses r WHERE r.Ticket_ID=st.ID AND r.Is_Deleted=0 AND CHARINDEX('[[INTERNAL_NOTE]]',ISNULL(r.Content,'') COLLATE Latin1_General_100_CI_AS)=0) ResponseCount,
                (SELECT COUNT(*) FROM Support_Ticket_Attachments a WHERE a.Ticket_ID=st.ID AND a.Is_Deleted=0) AttachmentCount
            FROM PageIds q JOIN dbo.Support_Tickets_Interactive st ON st.ID=q.ID
            LEFT JOIN Departments fd ON fd.ID=st.From_Department LEFT JOIN Departments td ON td.ID=st.To_Department
            LEFT JOIN User_Profiles up ON up.User_ID=st.Created_By LEFT JOIN User_Profiles aup ON aup.User_ID=st.Assigned_To
            {authorizedWhere}
            ORDER BY {order};
            DROP TABLE {queue};";
    }

    private static string SearchFilter(string? searchText, DynamicParameters parameters)
    {
        if (string.IsNullOrWhiteSpace(searchText))
            return "";

        const string ticketCodePrefix = "SUP-";
        var search = searchText.Trim();
        var idText = search.StartsWith(ticketCodePrefix, StringComparison.OrdinalIgnoreCase) ? search[ticketCodePrefix.Length..] : search;
        parameters.Add("Search", "%" + search.Replace("~", "~~").Replace("%", "~%").Replace("_", "~_").Replace("[", "~[") + "%");
        parameters.Add("SearchId", int.TryParse(idText, out var id) ? id : -1);
        return @" AND (st.ID=@SearchId OR st.Title LIKE @Search ESCAPE '~' OR st.Description LIKE @Search ESCAPE '~'
                OR EXISTS (SELECT 1 FROM Departments d WHERE d.Product_ID=st.Product_ID AND d.ID IN (st.From_Department,st.To_Department) AND d.Name LIKE @Search ESCAPE '~')
                OR EXISTS (SELECT 1 FROM User_Profiles up WHERE up.User_ID=st.Assigned_To AND CONCAT(up.Name,' ',up.Surname) LIKE @Search ESCAPE '~'))";
    }

    /// <summary>One bound VALUES row per priority, so SQL and <see cref="TicketSlaCalculator"/> use the same targets.</summary>
    private static string SlaTargetRows(IReadOnlyDictionary<string, SupportTicketSlaPolicy> policies, DynamicParameters parameters)
    {
        var priorities = new[] { "low", "medium", "high", "critical" }
            .Concat(policies.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var rows = new List<string>();
        for (var i = 0; i < priorities.Length; i++)
        {
            var policy = policies.TryGetValue(priorities[i], out var custom) ? custom : TicketSlaCalculator.DefaultPolicy(priorities[i]);
            parameters.Add($"Priority{i}", priorities[i]);
            parameters.Add($"First{i}", policy.FirstResponseMinutes);
            parameters.Add($"Resolution{i}", policy.ResolutionMinutes);
            rows.Add($"(@Priority{i},@First{i},@Resolution{i})");
        }

        var fallback = TicketSlaCalculator.DefaultPolicy("medium");
        parameters.Add("DefaultFirst", fallback.FirstResponseMinutes);
        parameters.Add("DefaultResolution", fallback.ResolutionMinutes);
        return string.Join(",", rows);
    }

    public static string ScopePredicate(string scope) => (scope ?? "").Trim().ToLowerInvariant() switch
    {
        "assigned-to-me" => "q.Assigned_To=@UserId",
        "my-tickets" => "q.Created_By=@UserId",
        "department-tickets" => "q.To_Department IN @DepartmentIds",
        "unassigned" => "q.Assigned_To IS NULL",
        "awaiting-my-response" => "q.AwaitingResponse=1",
        "sla-at-risk" => "q.ActiveRisk=1",
        "open-tickets" => "q.IsActive=1",
        "resolved-today" => "q.IsActive=0 AND q.IsUnverifiable=0 AND q.Completed_At>=@TodayStart AND q.Completed_At<@TodayEnd",
        _ => "1=1"
    };

    public static string OrderBy(string sort) => (sort ?? "").Trim().ToLowerInvariant() switch
    {
        "oldest-waiting" => "COALESCE(q.Updated_At,q.Created_At) ASC,q.ID ASC",
        "highest-priority" => "CASE q.Priority WHEN 'critical' THEN 4 WHEN 'high' THEN 3 WHEN 'medium' THEN 2 ELSE 1 END DESC,q.ID DESC",
        "sla-risk" => "q.ActiveRisk DESC,q.IsActive DESC,CASE WHEN q.IsActive=1 THEN q.IsBreached ELSE 0 END DESC,q.ResolutionDueAt ASC,q.ID DESC",
        "newest-created" => "q.Created_At DESC,q.ID DESC",
        _ => "COALESCE(q.Updated_At,q.Created_At) DESC,q.ID DESC"
    };
}
