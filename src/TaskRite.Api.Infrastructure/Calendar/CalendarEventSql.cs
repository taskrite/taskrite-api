namespace TaskRite.Api.Infrastructure.Calendar;

/// <summary>SQL shared by the calendar queries. They use the aliases e (event), ep (the user's own invitation), t (related task), u and up (person).</summary>
internal static class CalendarEventSql
{
    internal const string ProfileFullName = "LTRIM(RTRIM(CONCAT(up.Name, ' ', up.Surname)))";

    /// <summary>First and last name from the profile, or the user name when the profile has neither.</summary>
    internal const string PersonName = "COALESCE(NULLIF(" + ProfileFullName + ", ''), u.Username)";

    /// <summary>The columns of <c>CalendarEventDto</c>.</summary>
    internal const string EventColumns = @"
                e.Id,
                e.ProductId,
                e.OwnerUserId,
                e.DepartmentId,
                t.Id AS RelatedTaskId,
                e.Title,
                e.Description,
                e.StartDateTime,
                e.EndDateTime,
                e.AllDay,
                e.EventType,
                e.Visibility,
                e.Location,
                e.MeetingUrl,
                e.ReminderMinutes,
                e.Color,
                e.Priority,
                e.Status,
                CASE
                    WHEN NULLIF(" + ProfileFullName + @", '') IS NOT NULL
                        THEN " + ProfileFullName + @"
                    ELSE u.Username
                END AS OwnerName,
                t.Title AS RelatedTaskTitle,
                CAST(CASE WHEN e.OwnerUserId = @UserId THEN 1 ELSE 0 END AS bit) AS IsOwner,
                CAST(CASE WHEN ep.Id IS NULL THEN 0 ELSE 1 END AS bit) AS IsInvited,
                ep.InvitationStatus,
                (
                    SELECT COUNT(1)
                    FROM dbo.CalendarEventParticipants epc
                    WHERE epc.CalendarEventId = e.Id AND epc.IsDeleted = 0
                ) AS ParticipantCount,
                CAST(CASE WHEN t.Id IS NULL THEN 0 ELSE 1 END AS bit) AS IsTaskBacked";

    internal const string EventSource = @"
            FROM dbo.CalendarEvents e
            INNER JOIN dbo.Users u ON u.ID = e.OwnerUserId
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
            LEFT JOIN dbo.Tasks t ON t.Id = e.RelatedTaskId AND t.ProductId = e.ProductId AND t.IsDeleted = 0
            LEFT JOIN dbo.CalendarEventParticipants ep
                ON ep.CalendarEventId = e.Id
               AND ep.UserId = @UserId
               AND ep.IsDeleted = 0";

    /// <summary>True for the owner, an invited user, and members of the product or department the event is shared with.</summary>
    internal const string VisibleToUser = @"
              (
                    e.OwnerUserId = @UserId
                    OR ep.Id IS NOT NULL
                    OR (
                        e.Visibility IN ('Team', 'Company')
                        AND EXISTS (
                            SELECT 1
                            FROM dbo.Product_Users pu
                            WHERE pu.Product_ID = e.ProductId
                              AND pu.User_ID = @UserId
                              AND (pu.IS_DELETED = 0 OR pu.IS_DELETED IS NULL)
                        )
                    )
                    OR (
                        e.Visibility = 'Department'
                        AND e.DepartmentId IS NOT NULL
                        AND EXISTS (
                            SELECT 1
                            FROM dbo.Department_Users du
                            INNER JOIN dbo.Departments d ON d.ID = du.Department_ID
                            WHERE du.User_ID = @UserId
                              AND du.Is_Deleted = 0
                              AND d.Is_Deleted = 0
                              AND d.ID = e.DepartmentId
                              AND d.Product_ID = e.ProductId
                        )
                    )
              )";
}
