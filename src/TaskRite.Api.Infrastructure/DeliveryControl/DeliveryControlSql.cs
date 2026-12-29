using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.SupportTickets;

namespace TaskRite.Api.Infrastructure.DeliveryControl;

/// <summary>
/// The delivery control batch, one member per step. The steps share temporary tables and are sent as one command:
/// OpenFollowups, FollowupActivity and Policies feed Base, which becomes Delivery (with risk) and then Filtered.
/// </summary>
internal static class DeliveryControlSql
{
    internal static string Batch(SqlDialect dialect)
    {
        var p = new DeliverySqlPieces(dialect);
        return string.Join("\n",
            FollowupScope(p),
            SlaPolicies(p),
            OpenTasks(p),
            OpenTickets(p),
            BaseSelection(p),
            DeliveryRiskSql.For(dialect),
            RiskFilter(p),
            Metrics(p),
            ListFilter(p),
            Pages(p),
            DropTables(p));
    }

    // Follow-ups the viewer takes part in, and the last answer per work item. Both stay empty while follow-ups are off.
    private static string FollowupScope(DeliverySqlPieces p) => $$"""
        {{p.Create("OpenFollowups")}}SELECT WorkType,WorkId,MIN(Id) AS Id,RequestedToUserId AS Recipient{{p.Into("OpenFollowups")}}
        FROM dbo.DeliveryFollowups
        WHERE @Followups=1 AND ProductId=@ProductId AND Status='awaitingResponse' AND (RequestedByUserId=@UserId OR RequestedToUserId=@UserId)
        GROUP BY WorkType,WorkId,RequestedToUserId;
        {{p.Create("FollowupActivity")}}SELECT WorkType,WorkId,At,UserId{{p.Into("FollowupActivity")}}
        FROM (
          SELECT f.WorkType,f.WorkId,CAST(SWITCHOFFSET(e.CreatedAt,'+03:00') AS datetime2) AS At,e.ActorUserId AS UserId,
            ROW_NUMBER() OVER(PARTITION BY f.WorkType,f.WorkId ORDER BY e.CreatedAt DESC,e.Id DESC) AS n
          FROM dbo.DeliveryFollowups f JOIN dbo.DeliveryFollowupEvents e ON e.FollowupId=f.Id
          WHERE @Followups=1 AND f.ProductId=@ProductId AND e.Kind='answered') answers
        WHERE n=1;
        """;

    private static string SlaPolicies(DeliverySqlPieces p) => $$"""
        {{p.Create("Policies")}}SELECT "Priority" AS Priority,"FirstResponseMinutes" AS FirstResponseMinutes,"ResolutionMinutes" AS ResolutionMinutes{{p.Into("Policies")}}
        FROM {{p.Policies}};
        """;

    // Open tasks in the same shape as tickets; everything about SLA stays NULL.
    private static string OpenTasks(DeliverySqlPieces p) => $$"""
        {{p.Create("Base")}}WITH Tasks AS (
          SELECT 'Task' WorkType,t.Id,t.Title,t.Priority,COALESCE(pc.ColumnLabel,pc.ColumnName,'Unknown') Status,
            LOWER(REPLACE(LTRIM(RTRIM(pc.Status)),'_','-')) CanonicalStatus,
            CASE WHEN pr.Principal_Type='AGENT' THEN NULL ELSE COALESCE(pr.User_ID,t.AssigneeId) END AssigneeUserId,
            COALESCE(NULLIF(LTRIM(RTRIM(CONCAT(up.Name,' ',up.Surname))),''),NULLIF(t.Assignee,''),'Unassigned') Assignee,
            up.AvatarUrl AssigneeAvatarUrl,up.AvatarUrl AssigneeProfileImageUrl,CAST('' AS national character varying(256)) Department,
            CAST(NULL AS int) FromDepartmentId,CAST(NULL AS int) ToDepartmentId,t.DueDate,t.DueDate TargetAt,
            {{p.Minutes("@LocalNow", "t.DueDate")}} RemainingMinutes,
            activity.At LastActivityAt,activity.Kind LastActivityType,activity.UserId LastActivityUserId,
            CAST(NULL AS datetime2) FirstResponseDueAt,CAST(NULL AS datetime2) FirstResponseAt,CAST(NULL AS datetime2) ResolutionDueAt,
            CAST(NULL AS {{p.Flag}}) FirstResponseBreached,CAST(NULL AS {{p.Flag}}) ResolutionBreached,CAST(NULL AS national character varying(32)) SlaBreachType,
            CAST(NULL AS national character varying(32)) SlaState,CAST(NULL AS {{p.Flag}}) SlaPaused,CAST(NULL AS int) SlaRemainingMinutes,
            CAST(NULL AS int) SlaPercentage,CAST(NULL AS int) FirstMinutes
          FROM dbo.Tasks t
          LEFT JOIN dbo.ProductColumns pc ON pc.Id=t.ProductColumnId AND pc.ProductId=t.ProductId
          LEFT JOIN dbo.Principals pr ON pr.ID=t.AssigneePrincipalId
          {{p.OuterApply}} (SELECT{{p.Dialect.Top("1")}}profile.Name,profile.Surname,profile.AvatarUrl FROM dbo.User_Profiles profile
            WHERE profile.User_ID=CASE WHEN pr.Principal_Type='AGENT' THEN NULL ELSE COALESCE(pr.User_ID,t.AssigneeId) END ORDER BY profile.ID DESC{{p.Dialect.Limit("1")}}) up{{p.OuterApplyEnd}}
          {{p.OuterApply}} (SELECT{{p.Dialect.Top("1")}}a.At,a.Kind,a.UserId FROM (
            SELECT t.UpdatedAt AS At,CAST('task_updated' AS national character varying(40)) Kind,t.UpdatedBy UserId WHERE t.UpdatedAt>t.CreatedAt
            UNION ALL SELECT h.Created_At,h.Action_Type,h.Actor_User_ID FROM dbo.Task_History h WHERE h.Task_ID=t.Id AND LOWER(h.Action_Type) NOT IN ('created','task_created','create')
            UNION ALL SELECT c.CreatedAt,'comment',cp.User_ID FROM dbo.TaskComments c JOIN dbo.Principals cp ON cp.ID=c.Principal_ID AND cp.Principal_Type='USER' WHERE c.TaskId=t.Id AND ISNULL(c.IsDeleted,0)=0
            UNION ALL SELECT a.At,'followup_answer',a.UserId FROM {{p.Table("FollowupActivity")}} a WHERE a.WorkType='Task' AND a.WorkId=t.Id
          ) a WHERE a.At<=@Now ORDER BY a.At DESC,a.Kind,a.UserId{{p.Dialect.Limit("1")}}) activity{{p.OuterApplyEnd}}
          WHERE t.ProductId=@ProductId AND t.IsDeleted=0 AND @CanReadTasks=1
            AND LOWER(COALESCE(pc.Status,'')) NOT IN ('done','completed','production')
        """;

    // Open tickets the viewer may see, with their SLA targets and state.
    private static string OpenTickets(DeliverySqlPieces p) => $$"""
        ), TicketBase AS (
          SELECT st.ID Id,st.Title,st.Priority,st.Status,st.Created_At,st.Assigned_To AssigneeUserId,
            COALESCE(NULLIF(LTRIM(RTRIM(CONCAT(up.Name,' ',up.Surname))),''),'Unassigned') Assignee,
            up.AvatarUrl,COALESCE(td.Name,fd.Name,'') Department,st.From_Department FromDepartmentId,st.To_Department ToDepartmentId,
            COALESCE(pol.FirstResponseMinutes,CASE LOWER(st.Priority) WHEN 'critical' THEN 60 WHEN 'high' THEN 120 WHEN 'low' THEN 1440 ELSE 480 END) FirstMinutes,
            COALESCE(pol.ResolutionMinutes,CASE LOWER(st.Priority) WHEN 'critical' THEN 480 WHEN 'high' THEN 1440 WHEN 'low' THEN 7200 ELSE 4320 END) ResolutionMinutes,
            {{InteractiveTicketSlaSql.FirstResponseAt}} FirstResponseAt,
            activity.At LastActivityAt,activity.Kind LastActivityType,activity.UserId LastActivityUserId
          FROM dbo.Support_Tickets_Interactive st
          LEFT JOIN dbo.Departments td ON td.ID=st.To_Department AND td.Product_ID=st.Product_ID
          LEFT JOIN dbo.Departments fd ON fd.ID=st.From_Department AND fd.Product_ID=st.Product_ID
          {{p.OuterApply}} (SELECT{{p.Dialect.Top("1")}}profile.Name,profile.Surname,profile.AvatarUrl FROM dbo.User_Profiles profile WHERE profile.User_ID=st.Assigned_To ORDER BY profile.ID DESC{{p.Dialect.Limit("1")}}) up{{p.OuterApplyEnd}}
          LEFT JOIN {{p.Table("Policies")}} pol ON LOWER(pol.Priority)=LOWER(st.Priority)
          {{p.OuterApply}} (SELECT{{p.Dialect.Top("1")}}a.At,a.Kind,a.UserId FROM (
            SELECT st.Updated_At AS At,CAST('ticket_updated' AS national character varying(40)) Kind,CAST(NULL AS int) UserId WHERE st.Updated_At>st.Created_At
            UNION ALL SELECT h.Created_At,h.Action_Type,h.Actor_User_ID FROM dbo.Support_Ticket_History h WHERE h.Ticket_ID=st.ID AND LOWER(h.Action_Type) NOT IN ('created','ticket_created','create')
            UNION ALL SELECT r.Created_At,'response',r.Created_By FROM dbo.Support_Ticket_Responses r WHERE r.Ticket_ID=st.ID AND r.Is_Deleted=0 AND r.Created_By IS NOT NULL
            UNION ALL SELECT a.At,'followup_answer',a.UserId FROM {{p.Table("FollowupActivity")}} a WHERE a.WorkType='Ticket' AND a.WorkId=st.ID
          ) a WHERE a.At<=@Now ORDER BY a.At DESC,a.Kind,a.UserId{{p.Dialect.Limit("1")}}) activity{{p.OuterApplyEnd}}
          WHERE st.Product_ID=@ProductId AND {{InteractiveTicketAuthorization.VisiblePredicate}}
            AND st.Status IN ('open','in-progress','in_progress','reopened')
            AND ((EXISTS{{p.Dialect.JsonNumbers("@DepartmentIds")}} AND (st.From_Department IN {{p.Dialect.JsonNumbers("@DepartmentIds")}} OR st.To_Department IN {{p.Dialect.JsonNumbers("@DepartmentIds")}}))
              OR (NOT EXISTS{{p.Dialect.JsonNumbers("@DepartmentIds")}} AND (st.Created_By=@UserId OR st.Assigned_To=@UserId)))
        ), Targets AS (
          SELECT *,CASE WHEN FirstMinutes>0 AND ResolutionMinutes>0 THEN {{p.Dialect.DateAdd("minute", "FirstMinutes", "Created_At")}} END FirstResponseDueAt,
            CASE WHEN FirstMinutes>0 AND ResolutionMinutes>0 THEN {{p.Dialect.DateAdd("minute", "ResolutionMinutes", "Created_At")}} END ResolutionDueAt FROM TicketBase
        ), Timed AS (
          SELECT *,CAST(CASE WHEN FirstResponseDueAt IS NULL THEN NULL WHEN COALESCE(FirstResponseAt,@Now)>FirstResponseDueAt THEN 1 ELSE 0 END AS {{p.Flag}}) FirstResponseBreached,
            CAST(CASE WHEN ResolutionDueAt IS NULL THEN NULL WHEN @Now>ResolutionDueAt THEN 1 ELSE 0 END AS {{p.Flag}}) ResolutionBreached,
            CASE WHEN ResolutionDueAt IS NULL THEN 'unknown' WHEN @Now<Created_At THEN 'notStarted' ELSE 'active' END SlaState,
            CASE WHEN FirstResponseAt IS NULL AND FirstResponseDueAt<ResolutionDueAt THEN FirstResponseDueAt ELSE ResolutionDueAt END TargetAt FROM Targets
        ), Tickets AS (
          SELECT 'Ticket' WorkType,Id,Title,Priority,Status,LOWER(REPLACE(Status,'_','-')) CanonicalStatus,AssigneeUserId,Assignee,
            AvatarUrl AssigneeAvatarUrl,AvatarUrl AssigneeProfileImageUrl,Department,FromDepartmentId,ToDepartmentId,
            CAST(NULL AS datetime2) DueDate,TargetAt,{{p.Minutes("@Now", "TargetAt")}} RemainingMinutes,
            LastActivityAt,LastActivityType,LastActivityUserId,FirstResponseDueAt,FirstResponseAt,ResolutionDueAt,FirstResponseBreached,ResolutionBreached,
            CASE WHEN FirstResponseBreached=1 AND ResolutionBreached=1 THEN 'both' WHEN FirstResponseBreached=1 THEN 'firstResponse' WHEN ResolutionBreached=1 THEN 'resolution' END SlaBreachType,
            SlaState,CAST(NULL AS {{p.Flag}}) SlaPaused,{{p.Minutes("@Now", "TargetAt")}} SlaRemainingMinutes,
            CASE WHEN ResolutionMinutes<=0 THEN NULL WHEN @Now<Created_At THEN 0 WHEN @Now>=ResolutionDueAt THEN 100
              ELSE CAST(FLOOR({{p.Seconds("Created_At", "@Now")}}*100.0/(ResolutionMinutes*60.0)) AS int) END SlaPercentage,FirstMinutes FROM Timed
        )
        """;

    // Everything that passes the filters that also apply to the summary.
    private static string BaseSelection(DeliverySqlPieces p) => $$"""
        SELECT scope.*,CAST(NULL AS int) OpenFollowupId{{p.Into("Base")}} FROM (SELECT * FROM Tasks UNION ALL SELECT * FROM Tickets) scope
        WHERE (@Priority IS NULL OR LOWER(Priority)=@Priority) AND (@Status IS NULL OR LOWER(Status)=@Status)
          AND (@Search IS NULL OR CHARINDEX(@Search,LOWER(Title))>0 OR CHARINDEX(@Search,LOWER(Assignee))>0)
          AND (@DepartmentId IS NULL OR FromDepartmentId=@DepartmentId OR ToDepartmentId=@DepartmentId);
        """;

    private static string RiskFilter(DeliverySqlPieces p)
    {
        var delivery = p.Table("Delivery");
        return $$"""
        UPDATE {{delivery}} SET OpenFollowupId=(
          SELECT f.Id FROM {{p.Table("OpenFollowups")}} f
          WHERE f.WorkType={{delivery}}.WorkType AND f.WorkId={{delivery}}.Id AND f.Recipient={{delivery}}.AssigneeUserId);
        DELETE FROM {{delivery}} WHERE @Risk IS NOT NULL AND LOWER(RiskLevel)<>@Risk;
        """;
    }

    // First result: the summary. It ignores the work type, signal and quick view filters.
    private static string Metrics(DeliverySqlPieces p) => $$"""
        SELECT metric.Name,CAST(SUM(CASE WHEN d.WorkType='Task' THEN metric.Included ELSE 0 END) AS int) Tasks,
          CAST(SUM(CASE WHEN d.WorkType='Ticket' THEN metric.Included ELSE 0 END) AS int) Tickets
        FROM {{p.Table("Delivery")}} d {{p.CrossApply}} (VALUES ('activeWork',1),('atRisk',CASE WHEN OverdueFlag=1 OR BlockedFlag=1 OR AtRiskFlag=1 THEN 1 ELSE 0 END),
          ('dueSoon',DueSoonFlag),('overdue',OverdueFlag),('blocked',BlockedFlag),('delayed',DelayedFlag),('needsReview',ReviewFlag),('stale',StaleFlag),
          ('slaAtRisk',CASE WHEN WorkType='Ticket' AND AtRiskFlag=1 AND OverdueFlag=0 THEN 1 ELSE 0 END),
          ('unassignedCriticalWork',CASE WHEN Assignee='Unassigned' AND RiskLevel IN ('Critical','High') THEN 1 ELSE 0 END)) metric(Name,Included) GROUP BY metric.Name;
        """;

    private static string ListFilter(DeliverySqlPieces p) => $$"""
        {{p.Create("Filtered")}}SELECT *{{p.Into("Filtered")}} FROM {{p.Table("Delivery")}} WHERE (@WorkType IS NULL OR LOWER(WorkType)=@WorkType)
          AND (@Signal IS NULL OR @Signal='attention' AND PrimarySignal<>'onTrack' OR @Signal='risk' AND (OverdueFlag=1 OR BlockedFlag=1 OR AtRiskFlag=1)
            OR CHARINDEX(CONCAT('"',@Signal,'"'),LOWER(SignalsJson))>0)
          AND (@QuickView IS NULL OR @QuickView='risk' AND (OverdueFlag=1 OR BlockedFlag=1 OR AtRiskFlag=1)
            OR @QuickView='blocked' AND BlockedFlag=1 OR @QuickView='week' AND (WorkType='Task' AND TargetAt BETWEEN @LocalNow AND {{p.Dialect.DateAdd("day", "7", "@LocalNow")}}
              OR WorkType='Ticket' AND TargetAt BETWEEN @Now AND {{p.Dialect.DateAdd("day", "7", "@Now")}})
            OR @QuickView='clarification' AND CanonicalStatus IN ('pending-clarification','awaiting-clarification')
            OR @QuickView='acceptance' AND CanonicalStatus='awaiting-acceptance'
            OR @QuickView='unresolved' AND WorkType='Ticket' OR @QuickView='slarisk' AND WorkType='Ticket' AND (OverdueFlag=1 OR AtRiskFlag=1)
            OR @QuickView='awaitingresponse' AND OpenFollowupId IS NOT NULL);
        """;

    // Totals, the main page, the attention list, then the task page and the ticket page.
    private static string Pages(DeliverySqlPieces p)
    {
        var filtered = p.Table("Filtered");
        return $$"""
        SELECT CAST(COUNT(*) AS int) TotalCount,CAST(COUNT(CASE WHEN WorkType='Task' THEN 1 END) AS int) TaskCount,CAST(COUNT(CASE WHEN WorkType='Ticket' THEN 1 END) AS int) TicketCount FROM {{filtered}};
        SELECT * FROM {{filtered}} ORDER BY {{DeliveryRiskSql.Order}} OFFSET @Offset ROWS FETCH NEXT @Size ROWS ONLY;
        SELECT * FROM {{filtered}} ORDER BY {{DeliveryRiskSql.Order}} OFFSET 0 ROWS FETCH NEXT 20 ROWS ONLY;
        SELECT * FROM {{filtered}} WHERE WorkType='Task' ORDER BY {{DeliveryRiskSql.Order}} OFFSET @TaskOffset ROWS FETCH NEXT @TaskSize ROWS ONLY;
        SELECT * FROM {{filtered}} WHERE WorkType='Ticket' ORDER BY {{DeliveryRiskSql.Order}} OFFSET @TicketOffset ROWS FETCH NEXT @TicketSize ROWS ONLY;
        """;
    }

    private static string DropTables(DeliverySqlPieces p) => string.Concat(
        new[] { "Filtered", "Delivery", "Base", "Policies", "OpenFollowups", "FollowupActivity" }.Select(table => $"DROP TABLE {p.Table(table)};"));
}
