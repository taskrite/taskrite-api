-- Runs at every start of compose.yaml, after the migrations. API_PASSWORD and PLAN_LIMITS come from the environment of psql.
\getenv api_password API_PASSWORD
\getenv plan_limits PLAN_LIMITS
SET client_min_messages = warning;
SET search_path = dbo;

SELECT format('CREATE ROLE taskrite LOGIN PASSWORD %L', :'api_password')
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'taskrite') \gexec
-- The API reads and writes rows; only the migrator changes tables.
GRANT USAGE ON SCHEMA dbo, messaging TO taskrite;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA dbo, messaging TO taskrite;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA dbo, messaging TO taskrite;

INSERT INTO Smtp_Settings (Host, Port, Username, Password, Enable_Ssl, From_Email, From_Name)
SELECT 'mail', 1025, '', '', 0, 'taskrite@localhost', 'TaskRite'
WHERE NOT EXISTS (SELECT 1 FROM Smtp_Settings);

-- Plan limits are for people who offer TaskRite as a service, so they are off unless TASKRITE_PLAN_LIMITS is "on".
CREATE TEMPORARY TABLE free_plan_limits AS
SELECT Id AS PlanId, FeatureKey, LimitValue
FROM Plans, (VALUES ('MaxProducts', 3), ('MaxUsers', 5), ('MaxDepartments', 10), ('StorageMb', 512), ('MaxUploadFileMb', 10))
    AS standard (FeatureKey, LimitValue)
WHERE Code = 'free';
SELECT :'plan_limits' = 'off' AS off,
       -- Without a single limit the setting was "off" before: go back to the standard limits. Otherwise keep changed ones.
       :'plan_limits' = 'on' AND NOT EXISTS (
           SELECT 1 FROM PlanFeatures feature JOIN free_plan_limits standard USING (PlanId, FeatureKey)
           WHERE feature.LimitValue IS NOT NULL) AS restore,
       :'plan_limits' NOT IN ('off', 'on') AS invalid \gset
\if :invalid
    DO $$ BEGIN RAISE EXCEPTION 'TASKRITE_PLAN_LIMITS must be "off" or "on".'; END $$;
\elif :off
    UPDATE PlanFeatures SET LimitValue = NULL
    WHERE (PlanId, FeatureKey) IN (SELECT PlanId, FeatureKey FROM free_plan_limits);
    UPDATE PlanFeatures SET IsEnabled = 1
    WHERE PlanId IN (SELECT PlanId FROM free_plan_limits) AND FeatureKey = 'Customer_Ticket';
\elif :restore
    UPDATE PlanFeatures SET LimitValue = standard.LimitValue FROM free_plan_limits standard
    WHERE PlanFeatures.PlanId = standard.PlanId AND PlanFeatures.FeatureKey = standard.FeatureKey;
    UPDATE PlanFeatures SET IsEnabled = 0
    WHERE PlanId IN (SELECT PlanId FROM free_plan_limits) AND FeatureKey = 'Customer_Ticket';
\endif
