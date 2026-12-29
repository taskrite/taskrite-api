-- Runs at every start of compose.yaml, after the migrations. API_PASSWORD and PLAN_LIMITS come from the environment of sqlcmd.
SET NOCOUNT ON;
IF SUSER_ID(N'taskrite') IS NULL
    CREATE LOGIN taskrite WITH PASSWORD = N'$(API_PASSWORD)', DEFAULT_DATABASE = TaskRite;
IF USER_ID(N'taskrite') IS NULL
    CREATE USER taskrite FOR LOGIN taskrite;
ALTER ROLE db_owner ADD MEMBER taskrite;

IF NOT EXISTS (SELECT 1 FROM dbo.Smtp_Settings)
    INSERT dbo.Smtp_Settings (Host, Port, Username, Password, Enable_Ssl, From_Email, From_Name)
    VALUES (N'mail', 1025, N'', N'', 0, N'taskrite@localhost', N'TaskRite');

-- Plan limits are for people who offer TaskRite as a service, so they are off unless TASKRITE_PLAN_LIMITS is "on".
DECLARE @FreePlanLimits TABLE (FeatureKey NVARCHAR(100) PRIMARY KEY, LimitValue INT NOT NULL);
INSERT @FreePlanLimits VALUES
    (N'MaxProducts', 3), (N'MaxUsers', 5), (N'MaxDepartments', 10), (N'StorageMb', 512), (N'MaxUploadFileMb', 10);
DECLARE @FreePlanId INT = (SELECT Id FROM dbo.Plans WHERE Code = N'free');

IF N'$(PLAN_LIMITS)' = N'off'
BEGIN
    UPDATE feature SET LimitValue = NULL
    FROM dbo.PlanFeatures feature JOIN @FreePlanLimits standard ON standard.FeatureKey = feature.FeatureKey
    WHERE feature.PlanId = @FreePlanId;
    UPDATE dbo.PlanFeatures SET IsEnabled = 1 WHERE PlanId = @FreePlanId AND FeatureKey = N'Customer_Ticket';
END
ELSE IF N'$(PLAN_LIMITS)' = N'on'
BEGIN
    -- Without a single limit the setting was "off" before: go back to the standard limits. Otherwise keep changed ones.
    IF NOT EXISTS (
        SELECT 1 FROM dbo.PlanFeatures feature JOIN @FreePlanLimits standard ON standard.FeatureKey = feature.FeatureKey
        WHERE feature.PlanId = @FreePlanId AND feature.LimitValue IS NOT NULL)
    BEGIN
        UPDATE feature SET LimitValue = standard.LimitValue
        FROM dbo.PlanFeatures feature JOIN @FreePlanLimits standard ON standard.FeatureKey = feature.FeatureKey
        WHERE feature.PlanId = @FreePlanId;
        UPDATE dbo.PlanFeatures SET IsEnabled = 0 WHERE PlanId = @FreePlanId AND FeatureKey = N'Customer_Ticket';
    END
END
ELSE
    THROW 50000, N'TASKRITE_PLAN_LIMITS must be "off" or "on".', 1;
