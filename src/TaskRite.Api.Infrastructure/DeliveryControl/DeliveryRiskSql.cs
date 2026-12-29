using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.DeliveryControl;

// Shared by all list, count and pagination paths; editable labels are never evidence.
public static class DeliveryRiskSql
{
    /// <summary>The SQL Server text, which reads #Base and creates #Delivery.</summary>
    public static string Classify => For(SqlDialect.SqlServer);

    internal static string For(SqlDialect dialect)
    {
        var p = new DeliverySqlPieces(dialect);
        var windowEnd = dialect.DateAdd("day", "@Window", "@Now");
        return $$"""
        {{p.Create("Delivery")}}WITH Flags AS (
          SELECT *,
            CASE WHEN WorkType='Task' AND DueDate<@LocalNow OR WorkType='Ticket' AND SlaState='active' AND (FirstResponseAt IS NULL AND FirstResponseBreached=1 OR ResolutionBreached=1) THEN 1 ELSE 0 END OverdueFlag,
            CASE WHEN CanonicalStatus='blocked' THEN 1 ELSE 0 END BlockedFlag,
            CASE WHEN CanonicalStatus IN ('review','in-review','needs-review','pending-approval','awaiting-acceptance') THEN 1 ELSE 0 END ReviewFlag,
            CASE WHEN LastActivityAt<={{dialect.DateAdd("day", "-@StaleDays", "@Now")}} THEN 1 ELSE 0 END StaleFlag,
            CASE WHEN CanonicalStatus='delayed' THEN 1 ELSE 0 END DelayedFlag,
            CASE WHEN CanonicalStatus IN ('at-risk','delayed') OR WorkType='Ticket' AND SlaState='active' AND
              (SlaPercentage>=85 OR FirstResponseAt IS NULL AND @Now>={{dialect.DateAdd("minute", "-CASE WHEN FirstMinutes/4>15 THEN FirstMinutes/4 ELSE 15 END", "FirstResponseDueAt")}})
              THEN 1 ELSE 0 END AtRiskFlag,
            CASE WHEN WorkType='Task' AND DueDate>=@LocalNow AND DueDate<={{dialect.DateAdd("day", "@Window", "@LocalNow")}}
              OR WorkType='Ticket' AND SlaState='active' AND
                ((FirstResponseAt IS NULL AND FirstResponseDueAt>=@Now AND FirstResponseDueAt<={{windowEnd}})
                 OR ResolutionDueAt>=@Now AND ResolutionDueAt<={{windowEnd}}) THEN 1 ELSE 0 END DueSoonFlag
          FROM {{p.Table("Base")}}
        ), Classified AS (
          SELECT *,CASE WHEN OverdueFlag=1 THEN 'overdue' WHEN BlockedFlag=1 THEN 'blocked' WHEN AtRiskFlag=1 THEN 'atRisk'
            WHEN ReviewFlag=1 THEN 'needsReview' WHEN DueSoonFlag=1 THEN 'dueSoon' WHEN StaleFlag=1 THEN 'stale' ELSE 'onTrack' END PrimarySignal,
            CASE WHEN OverdueFlag=1 THEN 0 WHEN BlockedFlag=1 THEN 1 WHEN AtRiskFlag=1 THEN 2 WHEN ReviewFlag=1 THEN 3
              WHEN DueSoonFlag=1 THEN 4 WHEN StaleFlag=1 THEN 5 ELSE 6 END SortOrder
          FROM Flags
        )
        SELECT *, CAST(OverdueFlag AS bit) IsOverdue,
          CASE WHEN OverdueFlag=1 THEN 'Critical' WHEN BlockedFlag=1 OR AtRiskFlag=1 THEN 'High'
            WHEN ReviewFlag=1 OR DueSoonFlag=1 OR StaleFlag=1 THEN 'Medium' ELSE 'Low' END RiskLevel,
          CASE WHEN WorkType='Ticket' AND OverdueFlag=1 THEN 'SLA_BREACHED' WHEN WorkType='Ticket' AND AtRiskFlag=1 THEN 'SLA_AT_RISK'
            WHEN OverdueFlag=1 THEN 'OVERDUE' WHEN DueSoonFlag=1 THEN 'DUE_SOON' ELSE 'UPCOMING' END RiskReasonType,
          PrimarySignal RiskReason,
          CONCAT('[',SUBSTRING(CONCAT(CASE WHEN OverdueFlag=1 THEN ',"overdue"' ELSE '' END,
             CASE WHEN BlockedFlag=1 THEN ',"blocked"' ELSE '' END,CASE WHEN AtRiskFlag=1 THEN ',"atRisk"' ELSE '' END,
             CASE WHEN ReviewFlag=1 THEN ',"needsReview"' ELSE '' END,CASE WHEN DueSoonFlag=1 THEN ',"dueSoon"' ELSE '' END,
             CASE WHEN StaleFlag=1 THEN ',"stale"' ELSE '' END,CASE WHEN PrimarySignal='onTrack' THEN ',"onTrack"' ELSE '' END),2,200),']') SignalsJson,
          CASE WHEN WorkType='Task' AND DueDate IS NULL OR CanonicalStatus IS NULL OR LastActivityAt IS NULL
            OR WorkType='Ticket' AND SlaState='unknown' THEN 'partial' ELSE 'known' END Assessment
        {{p.Into("Delivery")}} FROM Classified;
        """;
    }

    public const string Order = "SortOrder,CASE WHEN TargetAt IS NULL THEN 1 ELSE 0 END,TargetAt,CASE LOWER(Priority) WHEN 'critical' THEN 0 WHEN 'high' THEN 1 WHEN 'medium' THEN 2 WHEN 'low' THEN 3 ELSE 4 END,WorkType,Id";
}
