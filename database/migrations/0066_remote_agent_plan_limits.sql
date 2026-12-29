-- Additive: Remote Agent limits per plan, managed in dbo.PlanFeatures like every other plan quota.
--  * MaxRemoteAgents        : remote agents an account may create.
--  * MaxConcurrentAgentJobs : agent jobs of an account that may run at the same time (others wait in the queue).
--  * MaxAgentTasksPerMonth  : agent jobs an account may start per calendar month (Turkey time).
-- LimitValue NULL = unlimited; IsEnabled 0 = Remote Agent not available on that plan.
-- Enterprise (self-hosted) installations are not limited by these rows.
-- Insert-only: values already edited in PlanFeatures are never overwritten.
-- Idempotent. Run only through DatabaseMigrator after target review. Never rewrite historical checksums.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.PlanFeatures', N'U') IS NOT NULL AND OBJECT_ID(N'dbo.Plans', N'U') IS NOT NULL
BEGIN
    DECLARE @FreePlanId INT = (SELECT TOP 1 Id FROM dbo.Plans WHERE Code = N'free');
    DECLARE @PremiumPlanId INT = (SELECT TOP 1 Id FROM dbo.Plans WHERE Code = N'premium');

    INSERT INTO dbo.PlanFeatures (PlanId, FeatureKey, IsEnabled, LimitValue)
    SELECT source.PlanId, source.FeatureKey, source.IsEnabled, source.LimitValue
    FROM (VALUES
        (@FreePlanId, N'MaxRemoteAgents', CAST(1 AS BIT), 1),
        (@FreePlanId, N'MaxConcurrentAgentJobs', CAST(1 AS BIT), 1),
        (@FreePlanId, N'MaxAgentTasksPerMonth', CAST(1 AS BIT), 30),
        (@PremiumPlanId, N'MaxRemoteAgents', CAST(1 AS BIT), 5),
        (@PremiumPlanId, N'MaxConcurrentAgentJobs', CAST(1 AS BIT), 5),
        (@PremiumPlanId, N'MaxAgentTasksPerMonth', CAST(1 AS BIT), NULL)
    ) AS source (PlanId, FeatureKey, IsEnabled, LimitValue)
    WHERE source.PlanId IS NOT NULL
      AND NOT EXISTS (SELECT 1 FROM dbo.PlanFeatures pf WHERE pf.PlanId = source.PlanId AND pf.FeatureKey = source.FeatureKey);
END;
GO
-- Monthly usage is counted per account and creation time.
IF OBJECT_ID(N'dbo.AgentStudioRemoteJobs', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RemoteJobs_AccountCreated' AND object_id = OBJECT_ID(N'dbo.AgentStudioRemoteJobs'))
    CREATE INDEX IX_RemoteJobs_AccountCreated ON dbo.AgentStudioRemoteJobs(AccountId, CreatedAt);
GO
