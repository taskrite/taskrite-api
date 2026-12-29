using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Dashboard;

/// <summary>
/// The single batch behind the dashboard statistics: canonical product/task and department-inbox scopes are
/// copied into temp tables first, and every section reads only those copies. No section accepts a client
/// supplied role, category, user id or permission override: <see cref="Scope"/> and <see cref="LeadDepartments"/>
/// check them again, and the batch takes their answer.
/// </summary>
internal static class DashboardStatsSql
{
    private static readonly string SqlServerBatch = Build(SqlDialect.SqlServer);
    private static readonly string PostgreSqlBatch = Build(SqlDialect.PostgreSql);

    internal static string Batch(SqlDialect dialect) => dialect.Provider == DatabaseProvider.PostgreSql ? PostgreSqlBatch : SqlServerBatch;

    internal static readonly string Scope = $"""
        SELECT CAST(CASE WHEN @TaskRead=1 AND EXISTS(SELECT 1 FROM dbo.Products p WHERE p.ID=@ProductId AND {TaskAccessPolicy.ScopedReadPredicate}) THEN 1 ELSE 0 END AS bit) AS TaskRead,
          CAST(CASE WHEN @TeamRead=1 AND EXISTS(SELECT 1 FROM dbo.Products p WHERE p.ID=@ProductId AND (p.Owner_User_ID=@UserId OR p.Manager_User_ID=@UserId)) THEN 1 ELSE 0 END AS bit) AS TeamScope
        """;

    /// <summary>The departments the user manages, or the selected one if the user manages it.</summary>
    internal const string LeadDepartments = """
        SELECT DISTINCT manager.Department_ID FROM dbo.Department_Users manager
        INNER JOIN dbo.Departments d ON d.ID=manager.Department_ID AND d.Product_ID=@ProductId AND d.Is_Deleted=0
        WHERE manager.User_ID=@UserId AND manager.Is_Deleted=0 AND LOWER(LTRIM(RTRIM(manager.Role)))='manager'
          AND (@DepartmentId IS NULL OR manager.Department_ID=@DepartmentId)
        """;

    // Only SQL Server marks a temp table by its name.
    private static string Tasks(SqlDialect d) => d.Provider == DatabaseProvider.PostgreSql ? "DashboardTasks" : "#DashboardTasks";
    private static string Tickets(SqlDialect d) => d.Provider == DatabaseProvider.PostgreSql ? "DashboardTickets" : "#DashboardTickets";

    private static string Temporary(SqlDialect d) => d.Provider == DatabaseProvider.PostgreSql ? "TEMPORARY " : "";

    // A date as the client expects it, for example 2026-05-04T00:00:00.
    private static string IsoText(SqlDialect d, string date) => d.Provider == DatabaseProvider.PostgreSql
        ? $"to_char({date},'YYYY-MM-DD\"T\"HH24:MI:SS')"
        // SQL Server only: PostgreSQL formats the date above.
        : $"CONVERT(varchar(33),{date},126)";

    // Parameters ending in At and the columns compared with them are stored moments; the others are calendar days.
    private static string LocalTime(string moment) => InstallationSqlTime.FromStored(moment, "@TimeZone");

    private static string Day(string moment) => $"CAST({LocalTime(moment)} AS date)";

    // Whose actions count for a department: its members.
    private const string ActivityActors = """
        (SELECT member.User_ID FROM dbo.Department_Users member INNER JOIN dbo.Departments d ON d.ID=member.Department_ID
            WHERE member.Department_ID IN @ActivityDepartments AND member.Is_Deleted=0 AND d.Is_Deleted=0 AND d.Product_ID=@ProductId)
        """;

    private static string VisibleItems(SqlDialect d) => $"""
        SELECT t.Id,t.Title,t.Priority,t.CreatedAt,t.UpdatedAt,t.CompletionAt,t.DueDate,
               LOWER(LTRIM(RTRIM(COALESCE(pc.Status,t.Status,'todo')))) AS Status,COALESCE(pc.ColumnLabel,pc.ColumnName,'') AS ColumnName,
               CASE WHEN principal.Principal_Type='USER' THEN principal.User_ID WHEN principal.ID IS NULL THEN t.AssigneeId END AS AssigneeUserId,
               COALESCE(NULLIF(LTRIM(RTRIM(CONCAT(up.Name,' ',up.Surname))),''),principal.Display_Name,'') AS Assignee
        INTO {Temporary(d)}{Tasks(d)} FROM dbo.Tasks t
        LEFT JOIN dbo.ProductColumns pc ON pc.Id=t.ProductColumnId AND pc.ProductId=t.ProductId
        LEFT JOIN dbo.Principals principal ON principal.ID=t.AssigneePrincipalId
        LEFT JOIN dbo.User_Profiles up ON up.User_ID=CASE WHEN principal.Principal_Type='USER' THEN principal.User_ID WHEN principal.ID IS NULL THEN t.AssigneeId END
        WHERE t.ProductId=@ProductId AND ISNULL(t.IsDeleted,0)=0 AND @TaskRead=1 AND t.CreatedAt<@EndAt
          AND EXISTS(SELECT 1 FROM dbo.Products p WHERE p.ID=@ProductId AND {TaskAccessPolicy.ScopedReadPredicate})
          AND (@DepartmentId IS NULL OR EXISTS(SELECT 1 FROM dbo.Department_Users du INNER JOIN dbo.Departments d ON d.ID=du.Department_ID
              WHERE du.Department_ID=@DepartmentId AND du.User_ID=CASE WHEN principal.Principal_Type='USER' THEN principal.User_ID WHEN principal.ID IS NULL THEN t.AssigneeId END
                AND du.Is_Deleted=0 AND d.Is_Deleted=0 AND d.Product_ID=@ProductId));

        SELECT st.ID,st.Title,st.Status,st.Priority,st.Assigned_To,st.Created_By,st.Created_At,st.Updated_At,st.Completed_At,st.To_Department,d.Name AS DepartmentName
        INTO {Temporary(d)}{Tickets(d)} FROM dbo.Support_Tickets_Interactive st INNER JOIN dbo.Departments d ON d.ID=st.To_Department AND d.Product_ID=st.Product_ID
        WHERE st.Product_ID=@ProductId AND ISNULL(st.Is_Deleted,0)=0 AND d.Is_Deleted=0 AND st.Created_At<@EndAt
          AND (@DepartmentId IS NULL OR st.To_Department=@DepartmentId)
          AND EXISTS(SELECT 1 FROM dbo.Department_Users du WHERE du.Department_ID=st.To_Department AND du.User_ID=@UserId AND du.Is_Deleted=0)
          AND EXISTS(SELECT 1 FROM dbo.Products p WHERE p.ID=@ProductId AND {ProductMembershipAccess.EligibleMemberPredicate});

        """;

    private static string TaskOverview(SqlDialect d) => $"""
        -- The weekly figures cover tasks created in the period. What is open right now does not depend on it.
        SELECT ISNULL(SUM(InPeriod),0) AS WeeklyTotalTasks,
          ISNULL(SUM(CASE WHEN Status='done' THEN InPeriod ELSE 0 END),0) AS WeeklyCompletedTasks,
          ISNULL(SUM(CASE WHEN Status IN ('inprogress','review') THEN InPeriod ELSE 0 END),0) AS WeeklyInProgressTasks,
          ISNULL(SUM(CASE WHEN Status NOT IN ('done','inprogress','review') THEN InPeriod ELSE 0 END),0) AS WeeklyPendingTasks,
          ISNULL(SUM(CASE WHEN Status<>'done' THEN 1 ELSE 0 END),0) AS MyOpenTaskCount,
          ISNULL(SUM(CASE WHEN Status<>'done' AND Priority IN ('high','critical') THEN 1 ELSE 0 END),0) AS OpenIssues
        FROM (SELECT Status,Priority,CASE WHEN CreatedAt>=@StartAt AND CreatedAt<@RangeEndAt THEN 1 ELSE 0 END AS InPeriod FROM {Tasks(d)}) task;

        SELECT Status,SUM(CASE WHEN CreatedAt>=@StartAt AND CreatedAt<@RangeEndAt THEN 1 ELSE 0 END) AS InPeriod,COUNT(*) AS Total
        FROM {Tasks(d)} GROUP BY Status;

        SELECT {Day("CreatedAt")} AS Date,COUNT(*) AS Created,0 AS Completed FROM {Tasks(d)}
        WHERE CreatedAt>=@StartAt AND CreatedAt<@RangeEndAt GROUP BY {Day("CreatedAt")}
        UNION ALL
        SELECT {Day("CompletionAt")},0,COUNT(*) FROM {Tasks(d)}
        WHERE CompletionAt>=@StartAt AND CompletionAt<@RangeEndAt GROUP BY {Day("CompletionAt")};

        SELECT {d.Top("8")} CONCAT('TASK-',Id) AS Id,Title,Priority,Assignee,ColumnName AS "column",{IsoText(d, "DueDate")} AS DueDate
        FROM {Tasks(d)} WHERE Status<>'done'
        ORDER BY CASE WHEN Priority='critical' THEN 0 WHEN Priority='high' THEN 1 ELSE 2 END,CASE WHEN DueDate IS NULL THEN 0 ELSE 1 END,DueDate,Id{d.Limit("8")};

        """;

    private static string TicketsAndAttention(SqlDialect d) => $"""
        -- Snapshots of today: an old ticket or task needs attention as much as one from the period.
        SELECT COUNT(*) AS OpenSupportTickets,
          ISNULL(SUM(CASE WHEN LOWER(Priority)='critical' THEN 1 ELSE 0 END),0) AS CriticalTickets,
          ISNULL(SUM(CASE WHEN Assigned_To IS NULL THEN 1 ELSE 0 END),0) AS UnassignedTickets
        FROM {Tickets(d)}
        WHERE LOWER(ISNULL(Status,'open')) NOT IN ('resolved','closed');

        SELECT {d.Top("8")} CONCAT('SUP-',ID) AS Id,Title,Status,Priority,DepartmentName AS CustomerName,{IsoText(d, "Created_At")} AS CreatedDate,'' AS SlaStatus
        FROM {Tickets(d)}
        WHERE LOWER(ISNULL(Status,'open')) NOT IN ('resolved','closed')
        ORDER BY CASE WHEN Priority='critical' THEN 0 WHEN Priority='high' THEN 1 ELSE 2 END,Created_At{d.Limit("8")};

        SELECT ISNULL(SUM(CASE WHEN Status<>'done' AND DueDate<@Today THEN 1 ELSE 0 END),0) AS OverdueTasks,
          ISNULL(SUM(CASE WHEN Status<>'done' AND DueDate>=@Today AND DueDate<@End THEN 1 ELSE 0 END),0) AS DueTodayTasks,
          ISNULL(SUM(CASE WHEN Status<>'done' AND Priority IN ('critical','high') THEN 1 ELSE 0 END),0) AS HighPriorityTasks
        FROM {Tasks(d)};

        """;

    private static string TeamAndDepartments(SqlDialect d) => $"""
        WITH HoursByUser AS (
          SELECT DeveloperId,SUM(Hours) AS Hours FROM dbo.TimeEntries
          WHERE ProductId=@ProductId AND ISNULL(IsDeleted,0)=0 AND Date>=@Start AND Date<@RangeEnd GROUP BY DeveloperId)
        SELECT task.Assignee AS Name,COUNT(*) AS Tasks,SUM(CASE WHEN task.Status='done' THEN 1 ELSE 0 END) AS Completed,
          CASE WHEN @ClockworkRead=1 THEN MAX(ISNULL(hours.Hours,0)) END AS Hours
        FROM {Tasks(d)} task LEFT JOIN HoursByUser hours ON hours.DeveloperId=task.AssigneeUserId
        WHERE @TeamScope=1 AND task.CreatedAt>=@StartAt AND task.CreatedAt<@RangeEndAt
        GROUP BY task.AssigneeUserId,task.Assignee ORDER BY COUNT(*) DESC,task.Assignee;

        SELECT DepartmentName AS Name,To_Department AS DepartmentId,COUNT(*) AS OpenRequests FROM {Tickets(d)}
        WHERE LOWER(ISNULL(Status,'open')) NOT IN ('resolved','closed')
        GROUP BY To_Department,DepartmentName ORDER BY To_Department;

        """;

    private static string RecentActivity(SqlDialect d) => $"""
        -- Activity is attributed to its actor: members see their own actions, department managers their
        -- department members' actions, product owners/managers everyone inside the already scoped items.
        SELECT {d.Top("10")} * FROM (
          SELECT CONCAT('task-',h.ID) AS Id,'task' AS Type,t.Title,COALESCE(NULLIF(LTRIM(RTRIM(CONCAT(up.Name,' ',up.Surname))),''),h.Actor_Name,'') AS "user",
                 h.Actor_User_ID AS ActorUserId,h.Action_Type AS Action,h.Field_Changed AS Field,LEFT(h.New_Value,120) AS Value,h.Created_At AS OccurredAt,CAST(t.Id AS varchar(40)) AS SourceId
          FROM dbo.Task_History h INNER JOIN {Tasks(d)} t ON t.Id=h.Task_ID LEFT JOIN dbo.User_Profiles up ON up.User_ID=h.Actor_User_ID
          WHERE h.Created_At>=@StartAt AND h.Created_At<@RangeEndAt AND (h.Actor_User_ID=@UserId OR @ActivityScope='product' OR h.Actor_User_ID IN {ActivityActors})
          UNION ALL
          SELECT CONCAT('ticket-',h.ID),'ticket',t.Title,COALESCE(NULLIF(LTRIM(RTRIM(CONCAT(up.Name,' ',up.Surname))),''),h.Actor_Name,''),
                 h.Actor_User_ID,h.Action_Type,h.Field_Changed,LEFT(h.New_Value,120),h.Created_At,CAST(t.ID AS varchar(40))
          FROM dbo.Support_Ticket_History h INNER JOIN {Tickets(d)} t ON t.ID=h.Ticket_ID LEFT JOIN dbo.User_Profiles up ON up.User_ID=h.Actor_User_ID
          WHERE h.Created_At>=@StartAt AND h.Created_At<@RangeEndAt AND (h.Actor_User_ID=@UserId OR @ActivityScope='product' OR h.Actor_User_ID IN {ActivityActors})
        ) activity ORDER BY OccurredAt DESC{d.Limit("10")};

        """;

    private static string HoursAndSla(SqlDialect d) => $"""
        SELECT ISNULL(SUM(Hours),0) FROM dbo.TimeEntries
        WHERE @ClockworkRead=1 AND ProductId=@ProductId AND DeveloperId=@UserId AND ISNULL(IsDeleted,0)=0 AND Date>=@Start AND Date<@RangeEnd;

        SELECT COUNT(*) AS Observations,
          CAST(ISNULL(AVG(CAST(CASE WHEN t.Completed_At<={d.DateAdd("minute", "p.ResolutionMinutes", "t.Created_At")} THEN 100.0 ELSE 0.0 END AS decimal(9,2))),0) AS decimal(38,6)) AS Compliance
        FROM {Tickets(d)} t INNER JOIN dbo.SupportTicketSlaPolicies p ON p.ProductId=@ProductId AND p.IsActive=1 AND LOWER(p.Priority)=LOWER(t.Priority)
        WHERE p.ResolutionMinutes>0 AND t.Completed_At IS NOT NULL AND LOWER(t.Status) IN ('resolved','closed') AND t.Created_At>=@StartAt AND t.Created_At<@RangeEndAt;

        """;

    private static string PersonalWork(SqlDialect d) => $"""
        -- Personal snapshots deliberately include old assigned work. Period completion is an event count.
        SELECT COUNT(CASE WHEN Status<>'done' THEN 1 END) AS "open",
          COUNT(CASE WHEN Status<>'done' AND DueDate<@Today THEN 1 END) AS Overdue,
          COUNT(CASE WHEN Status<>'done' AND DueDate>=@Today AND DueDate<@End THEN 1 END) AS DueToday,
          COUNT(CASE WHEN Status<>'done' AND DueDate>=@End AND DueDate<@UpcomingEnd THEN 1 END) AS Upcoming,
          COUNT(CASE WHEN Status<>'done' AND LOWER(Priority) IN('critical','high') THEN 1 END) AS HighPriority,
          COUNT(CASE WHEN Status='done' AND CompletionAt>=@StartAt AND CompletionAt<@RangeEndAt THEN 1 END) AS CompletedInPeriod
        FROM {Tasks(d)} WHERE AssigneeUserId=@UserId;

        SELECT {d.Top("8")} CONCAT('TASK-',Id) AS Id,Title,Priority,Status,ColumnName AS "column",{IsoText(d, "DueDate")} AS DueDate
        FROM {Tasks(d)} WHERE AssigneeUserId=@UserId AND Status<>'done'
        ORDER BY CASE WHEN DueDate<@Today THEN 0 WHEN DueDate>=@Today AND DueDate<@End THEN 1
          WHEN LOWER(Priority) IN('critical','high') THEN 2 WHEN DueDate>=@End AND DueDate<@UpcomingEnd THEN 3 ELSE 4 END,
          CASE WHEN DueDate IS NULL THEN 1 ELSE 0 END,DueDate,Id{d.Limit("8")};

        """;

    private static string ActiveSprints(SqlDialect d) => $"""
        SELECT {d.Top("3")} s.Id,s.Name,s.StartDate,s.EndDate,
          CASE WHEN s.EndDate IS NULL THEN NULL WHEN s.EndDate<@Today THEN 0 ELSE {d.DateDiff("day", "CAST(@Today AS datetime2)", "s.EndDate")} END AS RemainingDays,
          COUNT(DISTINCT t.Id) AS TotalTasks,COUNT(DISTINCT CASE WHEN t.Status='done' THEN t.Id END) AS CompletedTasks
        FROM dbo.TaskSprints s
        LEFT JOIN dbo.TaskSprintAssignments a ON a.SprintId=s.Id AND a.IsDeleted=0
        LEFT JOIN {Tasks(d)} t ON t.Id=a.TaskId
        WHERE @TaskRead=1 AND s.ProductId=@ProductId AND s.IsDeleted=0 AND s.Status='active'
        GROUP BY s.Id,s.Name,s.StartDate,s.EndDate
        HAVING @DepartmentId IS NULL OR COUNT(DISTINCT t.Id)>0 ORDER BY s.Id DESC{d.Limit("3")};

        """;

    private static string WeekIndex(SqlDialect d, string moment) => d.DateDiff("day", "CAST(@WeeksStart AS datetime2)", LocalTime(moment)) + "/7";

    private static string TeamWeekly(SqlDialect d) => $"""
        -- Weekly team statistics: product leads see every visible record; a department manager sees the
        -- tasks assigned to members of the departments they manage and the requests sent to those departments.
        -- They count completions only: tasks moved to done, tickets resolved or closed.
        SELECT {WeekIndex(d, "CompletionAt")} AS WeekIndex,COUNT(*) AS Count FROM {Tasks(d)}
        WHERE (@WeeklyScope='product' OR (@WeeklyScope='department' AND AssigneeUserId IN {ActivityActors}))
          AND Status='done' AND CompletionAt>=@WeeksStartAt AND CompletionAt<@WeeksEndAt
        GROUP BY {WeekIndex(d, "CompletionAt")};

        SELECT {WeekIndex(d, "Completed_At")} AS WeekIndex,COUNT(*) AS Count FROM {Tickets(d)}
        WHERE (@WeeklyScope='product' OR (@WeeklyScope='department' AND To_Department IN @LeadDepartments))
          AND LOWER(ISNULL(Status,'')) IN ('resolved','closed') AND Completed_At>=@WeeksStartAt AND Completed_At<@WeeksEndAt
        GROUP BY {WeekIndex(d, "Completed_At")};

        SELECT {d.Top("12")} x.UserId,COALESCE(NULLIF(LTRIM(RTRIM(CONCAT(up.Name,' ',up.Surname))),''),MAX(x.Name),'') AS Name,
          CAST(SUM(x.Tasks) AS int) AS CompletedTasks,CAST(SUM(x.Tickets) AS int) AS ResolvedTickets
        FROM (SELECT AssigneeUserId AS UserId,MAX(Assignee) AS Name,COUNT(*) AS Tasks,0 AS Tickets FROM {Tasks(d)}
              WHERE (@WeeklyScope='product' OR (@WeeklyScope='department' AND AssigneeUserId IN {ActivityActors}))
                AND Status='done' AND AssigneeUserId IS NOT NULL AND CompletionAt>=@StartAt AND CompletionAt<@RangeEndAt
              GROUP BY AssigneeUserId
              UNION ALL
              SELECT Assigned_To,'',0,COUNT(*) FROM {Tickets(d)}
              WHERE (@WeeklyScope='product' OR (@WeeklyScope='department' AND To_Department IN @LeadDepartments))
                AND Assigned_To IS NOT NULL AND LOWER(ISNULL(Status,'')) IN ('resolved','closed') AND Completed_At>=@StartAt AND Completed_At<@RangeEndAt
              GROUP BY Assigned_To) x
        LEFT JOIN dbo.User_Profiles up ON up.User_ID=x.UserId
        GROUP BY x.UserId,up.Name,up.Surname ORDER BY SUM(x.Tasks)+SUM(x.Tickets) DESC,x.UserId{d.Limit("12")};

        SELECT CAST(AVG(CAST({d.DateDiff("minute", "Created_At", "Completed_At")} AS decimal(12,2))) AS decimal(12,2)) FROM {Tickets(d)}
        WHERE (@WeeklyScope='product' OR (@WeeklyScope='department' AND To_Department IN @LeadDepartments))
          AND LOWER(ISNULL(Status,'')) IN ('resolved','closed') AND Completed_At>=@StartAt AND Completed_At<@RangeEndAt AND Completed_At>=Created_At;

        """;

    private static string FirstResponse(SqlDialect d) => $"""
        -- First response: the earliest reply by someone other than the requester, for tickets opened in the period.
        SELECT COUNT(*) AS Observations,CAST(AVG(CAST({d.DateDiff("minute", "answered.Created_At", "answered.FirstAt")} AS decimal(12,2))) AS decimal(12,2)) AS Minutes
        FROM (SELECT t.Created_At,(SELECT MIN(x.Created_At) FROM dbo.Support_Ticket_Responses x
                WHERE x.Ticket_ID=t.ID AND ISNULL(x.Is_Deleted,0)=0 AND x.Created_At>=t.Created_At AND (t.Created_By IS NULL OR x.Created_By IS NULL OR x.Created_By<>t.Created_By)) AS FirstAt
              FROM {Tickets(d)} t WHERE t.Created_At>=@StartAt AND t.Created_At<@RangeEndAt) answered
        WHERE answered.FirstAt IS NOT NULL;

        """;

    private static string Build(SqlDialect d) => VisibleItems(d)
        + TaskOverview(d)
        + TicketsAndAttention(d)
        + TeamAndDepartments(d)
        + RecentActivity(d)
        + HoursAndSla(d)
        + PersonalWork(d)
        + ActiveSprints(d)
        + TeamWeekly(d)
        + FirstResponse(d)
        + $"DROP TABLE {Tasks(d)};DROP TABLE {Tickets(d)};";
}
