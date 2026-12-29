using TaskRite.DatabaseMigrator;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class DatabaseMigrationContractTests
{
    [Fact]
    public void Discovery_uses_deterministic_filename_order_and_ignores_non_migrations()
    {
        using var directory = new TempDirectory();
        File.WriteAllText(Path.Combine(directory.Path, "0002_second.sql"), "SELECT 2;");
        File.WriteAllText(Path.Combine(directory.Path, "0001_first.sql"), "SELECT 1;");
        File.WriteAllText(Path.Combine(directory.Path, "README.sql"), "SELECT 0;");
        File.WriteAllText(Path.Combine(directory.Path, "0003 invalid.sql"), "SELECT 3;");

        var migrations = MigrationDiscovery.Discover(directory.Path);

        Assert.Collection(
            migrations,
            first => Assert.Equal("0001_first", first.MigrationId),
            second => Assert.Equal("0002_second", second.MigrationId));
    }

    [Fact]
    public void Discovery_computes_stable_sha256_checksum_from_file_content()
    {
        using var directory = new TempDirectory();
        var path = Path.Combine(directory.Path, "0001_first.sql");
        File.WriteAllText(path, "SELECT 1;");
        var original = MigrationDiscovery.Discover(directory.Path).Single().Checksum;

        File.WriteAllText(path, "SELECT 2;");
        var changed = MigrationDiscovery.Discover(directory.Path).Single().Checksum;

        Assert.NotEqual(original, changed);
        Assert.Matches("^[0-9a-f]{64}$", changed);
    }

    [Fact]
    public void Already_applied_migration_is_skipped_when_checksum_matches()
    {
        var migration = new MigrationFile("0001_first", "0001_first.sql", "SELECT 1;", "abc123");
        var applied = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["0001_first"] = "ABC123"
        };

        Assert.True(MigrationRunner.IsAlreadyApplied(migration, applied));
    }

    [Fact]
    public void Already_applied_migration_fails_when_checksum_changed()
    {
        var migration = new MigrationFile("0001_first", "0001_first.sql", "SELECT 1;", "abc123");
        var applied = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["0001_first"] = "def456"
        };

        var exception = Assert.Throws<InvalidOperationException>(() => MigrationRunner.IsAlreadyApplied(migration, applied));
        Assert.Contains("checksum differs", exception.Message);
    }

    [Fact]
    public void Batch_split_stops_at_go_boundaries_without_empty_batches()
    {
        var batches = MigrationRunner.SplitBatches("SELECT 1;\r\nGO\r\n\r\nGO\r\nSELECT 2;");

        Assert.Equal(new[] { "SELECT 1;", "SELECT 2;" }, batches);
    }

    [Theory]
    [InlineData("master")]
    [InlineData("model")]
    [InlineData("msdb")]
    [InlineData("tempdb")]
    public void Migrator_refuses_system_databases(string databaseName)
    {
        Assert.Throws<InvalidOperationException>(() => MigrationRunner.GuardTargetDatabase(databaseName));
    }

    [Theory]
    [InlineData("TaskRite_Legacy")]
    [InlineData("TaskRite_Integration_Test")]
    [InlineData("TaskRite_OnPrem_Customer")]
    public void Migrator_allows_named_application_databases(string databaseName)
    {
        MigrationRunner.GuardTargetDatabase(databaseName);
    }

    [Fact]
    public void Ci_pipeline_runs_the_migrator_tests()
    {
        var root = FindRepositoryRoot();
        var ci = File.ReadAllText(Path.Combine(root, ".gitlab-ci.yml"));

        Assert.Contains("TaskRite.DatabaseMigrator", ci);
    }

    [Fact]
    public void Baseline_migration_is_database_agnostic_and_contains_history_prerequisites()
    {
        var root = FindRepositoryRoot();
        var migration = File.ReadAllText(Path.Combine(root, "database", "migrations", "0001_current_integration_schema_baseline.sql"));

        Assert.DoesNotContain("USE [", migration, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE DATABASE", migration, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CREATE TABLE dbo.Users", migration);
    }

    [Fact]
    public void Payment_callback_migration_binds_callbacks_to_orders_and_unique_provider_events()
    {
        var root = FindRepositoryRoot();
        var migration = File.ReadAllText(Path.Combine(root, "database", "migrations", "0002_payment_callback_order_binding.sql"));

        Assert.DoesNotContain("USE [", migration, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE DATABASE", migration, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ALTER TABLE dbo.Orders ADD ProviderCode", migration);
        Assert.Contains("ALTER TABLE dbo.Orders ADD ProviderReference", migration);
        Assert.Contains("ALTER TABLE dbo.Orders ADD PaidAtUtc", migration);
        Assert.Contains("CREATE TABLE dbo.PaymentCallbackEvents", migration);
        Assert.Contains("UX_PaymentCallbackEvents_Provider_Event", migration);
        Assert.Contains("ON dbo.PaymentCallbackEvents(Provider, ProviderEventId)", migration);
        Assert.Contains("FK_PaymentCallbackEvents_Orders", migration);
    }

    [Fact]
    public void Current_schema_migration_completes_checkout_billing_and_payment_callback_contract()
    {
        var root = FindRepositoryRoot();
        var migration = File.ReadAllText(Path.Combine(root, "database", "migrations", "0003_complete_current_schema.sql"));

        Assert.DoesNotContain("USE [", migration, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE DATABASE", migration, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("TaskRite_Legacy", migration, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CREATE TABLE dbo.Orders", migration);
        Assert.Contains("CREATE TABLE dbo.OrderItems", migration);
        Assert.Contains("CREATE TABLE dbo.PaymentCallbackEvents", migration);
        Assert.Contains("CREATE TABLE dbo.BillingProfiles", migration);
        Assert.Contains("CREATE TABLE dbo.CheckoutSessions", migration);
        Assert.Contains("CREATE TABLE dbo.PlanPrices", migration);
        Assert.Contains("CREATE TABLE dbo.BillingPayments", migration);
        Assert.Contains("CREATE TABLE dbo.Messages", migration);
        Assert.Contains("ALTER TABLE dbo.Product_User_Permissions ADD Created_By", migration);
        Assert.Contains("ALTER TABLE dbo.Product_User_Permissions ADD Updated_By", migration);
        Assert.Contains("ALTER TABLE dbo.Orders ADD ProviderCode", migration);
        Assert.Contains("ALTER TABLE dbo.Orders ADD ProviderReference", migration);
        Assert.Contains("ALTER TABLE dbo.Orders ADD PaidAtUtc", migration);
        Assert.Contains("THROW 51000", migration);
        Assert.Contains("dbo.Orders.ProviderCode is missing", migration);
    }

    [Fact]
    public void Admin_auth_base_migration_bootstraps_admin_auth_tables_for_fresh_databases()
    {
        var root = FindRepositoryRoot();
        var migration = File.ReadAllText(Path.Combine(root, "database", "migrations", "0003_system_admin_auth_base.sql"));

        Assert.DoesNotContain("USE [", migration, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE DATABASE", migration, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("IF OBJECT_ID(N'dbo.System_Admin_Users', N'U') IS NULL", migration);
        Assert.Contains("CREATE TABLE dbo.System_Admin_Users", migration);
        Assert.Contains("CREATE TABLE dbo.System_Admin_RefreshTokens", migration);
        Assert.Contains("UX_System_Admin_Users_Username", migration);
        Assert.Contains("UX_System_Admin_Users_Email", migration);
        Assert.Contains("UX_System_Admin_RefreshTokens_TokenHash", migration);
    }

    [Fact]
    public void Plugin_installations_migration_bootstraps_plugin_access_runtime_contract()
    {
        var root = FindRepositoryRoot();
        var migration = File.ReadAllText(Path.Combine(root, "database", "migrations", "0006_plugin_installations.sql"));

        Assert.DoesNotContain("USE [", migration, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE DATABASE", migration, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("IF OBJECT_ID(N'dbo.PluginInstallations', N'U') IS NULL", migration);
        Assert.Contains("CREATE TABLE dbo.PluginInstallations", migration);
        Assert.Contains("PluginKey NVARCHAR(120) NOT NULL", migration);
        Assert.Contains("IsInstalled BIT NOT NULL", migration);
        Assert.Contains("InsertDateTime DATETIME2(0) NOT NULL", migration);
        Assert.Contains("UpdateDateTime DATETIME2(0) NULL", migration);
        Assert.Contains("UX_PluginInstallations_PluginKey", migration);
    }

    [Fact]
    public void Audit_logs_migration_bootstraps_audit_runtime_contract()
    {
        var root = FindRepositoryRoot();
        var migration = File.ReadAllText(Path.Combine(root, "database", "migrations", "0007_audit_logs.sql"));

        Assert.DoesNotContain("USE [", migration, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE DATABASE", migration, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("IF OBJECT_ID(N'dbo.Audit_Logs', N'U') IS NULL", migration);
        Assert.Contains("CREATE TABLE dbo.Audit_Logs", migration);
        Assert.Contains("ProductId INT NOT NULL", migration);
        Assert.Contains("ActorUserId INT NOT NULL", migration);
        Assert.Contains("[Action] NVARCHAR(120) NOT NULL", migration);
        Assert.Contains("MetadataJson NVARCHAR(MAX) NULL", migration);
        Assert.Contains("IX_Audit_Logs_Product_CreatedAt", migration);
    }

    [Fact]
    public void Calendar_reminder_migration_bootstraps_background_worker_runtime_contract()
    {
        var root = FindRepositoryRoot();
        var migration = File.ReadAllText(Path.Combine(root, "database", "migrations", "0008_calendar_reminder_runtime_tables.sql"));

        Assert.DoesNotContain("USE [", migration, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE DATABASE", migration, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CREATE TABLE dbo.CalendarEvents", migration);
        Assert.Contains("CREATE TABLE dbo.CalendarEventParticipants", migration);
        Assert.Contains("CREATE TABLE dbo.CalendarEventNotes", migration);
        Assert.Contains("CREATE TABLE dbo.CalendarEventReminders", migration);
        Assert.Contains("CREATE TABLE dbo.CalendarEventReminderDeliveries", migration);
        Assert.Contains("ReminderAtUtc DATETIME2(0) NOT NULL", migration);
        Assert.Contains("IX_CalendarEventReminderDeliveries_Due", migration);
    }

    [Fact]
    public void Task_detail_runtime_migration_bootstraps_projection_dependencies()
    {
        var root = FindRepositoryRoot();
        var migration = File.ReadAllText(Path.Combine(root, "database", "migrations", "0009_task_detail_runtime_contract.sql"));

        Assert.DoesNotContain("USE [", migration, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE DATABASE", migration, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ALTER TABLE dbo.Tasks ADD [Description]", migration);
        Assert.Contains("ALTER TABLE dbo.Tasks ADD Tags", migration);
        Assert.Contains("ALTER TABLE dbo.Tasks ADD AssigneePrincipalId", migration);
        Assert.Contains("CREATE TABLE dbo.Principals", migration);
        Assert.Contains("CREATE TABLE dbo.Agents", migration);
        Assert.Contains("CREATE TABLE dbo.TaskSprints", migration);
        Assert.Contains("CREATE TABLE dbo.TaskSprintAssignments", migration);
        Assert.Contains("CREATE TABLE dbo.TaskComments", migration);
        Assert.Contains("CREATE TABLE dbo.TaskAttachments", migration);
    }

    [Fact]
    public void Billing_repository_completes_payment_under_order_lock_and_same_transaction()
    {
        var root = FindRepositoryRoot();
        var repository = PartialSource.Read(Path.Combine(root, "src", "TaskRite.Api.Infrastructure", "Billing", "BillingRepository.cs"));

        Assert.Contains("dbo.Orders o{d.Hint(\"UPDLOCK, HOLDLOCK\")}", repository);
        Assert.Contains("o.OrderNumber = @OrderNumber){d.ForUpdate(\"o\")}", repository);
        Assert.Contains("Status IN ('pending_payment', 'payment_prepared')", repository);
        Assert.Contains("TryInsertPaymentEventAsync", repository);
        Assert.Contains("ExistingPaymentEventMatchesOrderAsync", repository);
        Assert.Contains("ex.IsUniqueViolation()", repository);
        Assert.Contains("UPDATE dbo.Orders", repository);
        Assert.Contains("INSERT INTO dbo.Subscriptions", repository);
        Assert.Contains("INSERT INTO dbo.BillingPayments", repository);
        Assert.Contains("transaction.CommitAsync", repository);
    }

    [Fact]
    public void User_auth_runtime_migration_bootstraps_otp_and_refresh_token_contract()
    {
        var root = FindRepositoryRoot();
        var migration = File.ReadAllText(Path.Combine(root, "database", "migrations", "0010_user_auth_runtime_tables.sql"));

        Assert.DoesNotContain("USE [", migration, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE DATABASE", migration, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CREATE TABLE dbo.Login_OTP_Tokens", migration);
        Assert.Contains("User_ID INT NOT NULL", migration);
        Assert.Contains("Temp_Token NVARCHAR(256) NOT NULL", migration);
        Assert.Contains("Is_Used BIT NOT NULL", migration);
        Assert.Contains("UX_Login_OTP_Tokens_Temp_Token_Active", migration);
        Assert.Contains("CREATE TABLE dbo.RefreshTokens", migration);
        Assert.Contains("Token NVARCHAR(512) NOT NULL", migration);
        Assert.Contains("IsRevoked BIT NOT NULL", migration);
        Assert.Contains("UX_RefreshTokens_Token", migration);
        Assert.Contains("IX_RefreshTokens_User_Active", migration);
    }

    [Fact]
    public void Smtp_settings_runtime_migration_bootstraps_email_delivery_contract()
    {
        var root = FindRepositoryRoot();
        var migration = File.ReadAllText(Path.Combine(root, "database", "migrations", "0016_smtp_settings_runtime_contract.sql"));

        Assert.DoesNotContain("USE [", migration, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE DATABASE", migration, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CREATE TABLE dbo.Smtp_Settings", migration);
        Assert.Contains("Host NVARCHAR(255) NOT NULL", migration);
        Assert.Contains("Port INT NOT NULL", migration);
        Assert.Contains("Enable_Ssl BIT NOT NULL", migration);
        Assert.Contains("From_Email NVARCHAR(255) NOT NULL", migration);
        Assert.Contains("From_Name NVARCHAR(255) NOT NULL", migration);
        Assert.Contains("Is_Active BIT NOT NULL", migration);
        Assert.Contains("Is_Deleted BIT NOT NULL", migration);
        Assert.Contains("IX_Smtp_Settings_Active", migration);
    }

    [Fact]
    public void Principals_runtime_migration_aligns_fresh_schema_with_repository_contracts()
    {
        var root = FindRepositoryRoot();
        var migration = File.ReadAllText(Path.Combine(root, "database", "migrations", "0017_principals_runtime_contract.sql"));

        Assert.DoesNotContain("USE [", migration, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE DATABASE", migration, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("COL_LENGTH(N'dbo.Principals', N'Is_Active') IS NULL", migration);
        Assert.Contains("ADD Is_Active BIT NOT NULL", migration);
        Assert.Contains("COL_LENGTH(N'dbo.Principals', N'Insert_Datetime') IS NULL", migration);
        Assert.Contains("ADD Insert_Datetime DATETIME2(0) NOT NULL", migration);
        Assert.Contains("IX_Principals_User_Active", migration);
        Assert.Contains("IX_Principals_Agent_Active", migration);
    }

    [Fact]
    public void Registration_runtime_migration_aligns_fresh_schema_with_self_serve_contract()
    {
        var root = FindRepositoryRoot();
        var migration = File.ReadAllText(Path.Combine(root, "database", "migrations", "0018_registration_runtime_contract.sql"));

        Assert.DoesNotContain("USE [", migration, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE DATABASE", migration, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("COL_LENGTH(N'dbo.Users', N'EmailVerificationToken') IS NULL", migration);
        Assert.Contains("ALTER TABLE dbo.Users ADD EmailVerificationToken NVARCHAR(256) NULL", migration);
        Assert.Contains("COL_LENGTH(N'dbo.Users', N'EmailVerificationTokenExpiry') IS NULL", migration);
        Assert.Contains("ALTER TABLE dbo.Users ADD EmailVerificationTokenExpiry DATETIME2(0) NULL", migration);
        Assert.Contains("IX_Users_EmailVerificationToken", migration);
        Assert.Contains("MERGE dbo.ProductRoles AS target", migration);
        Assert.Contains("N'cto'", migration);
        Assert.Contains("N'software_developer'", migration);
        Assert.Contains("WHEN NOT MATCHED THEN", migration);
    }

    [Fact]
    public void Support_ticket_runtime_migration_bootstraps_history_response_and_attachment_contract()
    {
        var root = FindRepositoryRoot();
        var migration = File.ReadAllText(Path.Combine(root, "database", "migrations", "0019_support_ticket_runtime_contract.sql"));
        var healthCheck = File.ReadAllText(Path.Combine(root, "src", "TaskRite.Api.Infrastructure", "Common", "HealthChecks", "SchemaMigrationHealthCheck.cs"));

        Assert.DoesNotContain("USE [", migration, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE DATABASE", migration, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("COL_LENGTH(N'dbo.Support_Tickets', N'Completed_At') IS NULL", migration);
        Assert.Contains("ALTER TABLE dbo.Support_Tickets ADD Completed_At DATETIME2(0) NULL", migration);
        Assert.Contains("IF OBJECT_ID(N'dbo.Support_Ticket_History', N'U') IS NULL", migration);
        Assert.Contains("CREATE TABLE dbo.Support_Ticket_History", migration);
        Assert.Contains("Action_Type NVARCHAR(100) NOT NULL", migration);
        Assert.Contains("Actor_User_ID INT NULL", migration);
        Assert.Contains("Actor_Name NVARCHAR(300) NULL", migration);
        Assert.Contains("Actor_Department NVARCHAR(300) NULL", migration);
        Assert.Contains("IX_Support_Ticket_History_Ticket_Created", migration);
        Assert.Contains("CREATE TABLE dbo.Support_Ticket_Responses", migration);
        Assert.Contains("Content NVARCHAR(MAX) NOT NULL", migration);
        Assert.Contains("Created_By INT NULL", migration);
        Assert.Contains("IX_Support_Ticket_Responses_Ticket_Active_Created", migration);
        Assert.Contains("CREATE TABLE dbo.Support_Ticket_Attachments", migration);
        Assert.Contains("File_Name NVARCHAR(512) NOT NULL", migration);
        Assert.Contains("File_Url NVARCHAR(1000) NULL", migration);
        Assert.Contains("IX_Support_Ticket_Attachments_Ticket_Active_Created", migration);
        Assert.Contains("dbo.Support_Tickets", healthCheck);
        Assert.Contains("Completed_At", healthCheck);
        Assert.Contains("dbo.Support_Ticket_History", healthCheck);
        Assert.Contains("dbo.Support_Ticket_Responses", healthCheck);
        Assert.Contains("dbo.Support_Ticket_Attachments", healthCheck);
    }

    [Fact]
    public void Password_reset_runtime_migration_bootstraps_forgot_password_contract()
    {
        var root = FindRepositoryRoot();
        var migration = File.ReadAllText(Path.Combine(root, "database", "migrations", "0020_password_reset_runtime_contract.sql"));
        var healthCheck = File.ReadAllText(Path.Combine(root, "src", "TaskRite.Api.Infrastructure", "Common", "HealthChecks", "SchemaMigrationHealthCheck.cs"));

        Assert.DoesNotContain("USE [", migration, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE DATABASE", migration, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("IF OBJECT_ID(N'dbo.Password_Reset_Tokens', N'U') IS NULL", migration);
        Assert.Contains("CREATE TABLE dbo.Password_Reset_Tokens", migration);
        Assert.Contains("User_ID INT NOT NULL", migration);
        Assert.Contains("Email NVARCHAR(320) NOT NULL", migration);
        Assert.Contains("Code NVARCHAR(32) NOT NULL", migration);
        Assert.Contains("Expires_At DATETIME2(0) NOT NULL", migration);
        Assert.Contains("Is_Code_Used BIT NOT NULL", migration);
        Assert.Contains("Reset_Token NVARCHAR(256) NULL", migration);
        Assert.Contains("Is_Reset_Used BIT NOT NULL", migration);
        Assert.Contains("IX_Password_Reset_Tokens_Email_Code_Active", migration);
        Assert.Contains("IX_Password_Reset_Tokens_Email_Reset_Active", migration);
        Assert.Contains("IX_Password_Reset_Tokens_User_Active", migration);
        Assert.Contains("dbo.Password_Reset_Tokens", healthCheck);
        Assert.Contains("Reset_Token", healthCheck);
    }

    [Fact]
    public void Product_task_runtime_schema_alignment_migration_covers_browser_workspace_contract()
    {
        var root = FindRepositoryRoot();
        var migration = File.ReadAllText(Path.Combine(root, "database", "migrations", "0011_product_task_runtime_schema_alignment.sql"));
        var compatibilityMigration = File.ReadAllText(Path.Combine(root, "database", "migrations", "0012_task_webhook_runtime_contract.sql"));
        var assignmentCompatibilityMigration = File.ReadAllText(Path.Combine(root, "database", "migrations", "0013_task_assignment_runtime_contract.sql"));
        var browserCompatibilityMigration = File.ReadAllText(Path.Combine(root, "database", "migrations", "0014_task_browser_runtime_contract.sql"));
        var assigneeCompatibilityMigration = File.ReadAllText(Path.Combine(root, "database", "migrations", "0015_task_assignee_runtime_contract.sql"));

        Assert.DoesNotContain("USE [", migration, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE DATABASE", migration, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ALTER TABLE dbo.Products ADD ProductImageUrl NVARCHAR(1000) NULL", migration);
        Assert.Contains("ALTER TABLE dbo.Product_Users ADD [Status] INT NOT NULL", migration);
        Assert.Contains("ALTER TABLE dbo.Product_Users ADD [Role] NVARCHAR(64) NULL", migration);
        Assert.Contains("ALTER TABLE dbo.Tasks ADD CreatedBy INT NULL", migration);
        Assert.Contains("ALTER TABLE dbo.Tasks ADD UpdatedBy INT NULL", migration);
        Assert.Contains("ALTER TABLE dbo.Tasks ADD CompletionAt DATETIME2(0) NULL", migration);
        Assert.Contains("ALTER TABLE dbo.Tasks ADD DeletedAt DATETIME2(0) NULL", migration);
        Assert.Contains("ALTER TABLE dbo.Tasks ADD DeletedBy INT NULL", migration);
        Assert.Contains("CREATE TABLE dbo.Task_History", migration);
        Assert.Contains("CREATE TABLE dbo.TaskNotes", migration);
        Assert.Contains("CREATE TABLE dbo.TaskSubTasks", migration);
        Assert.Contains("CompletedBy INT NULL", migration);
        Assert.Contains("CREATE TABLE dbo.User_Principals", migration);
        Assert.Contains("Task_ID INT NOT NULL", migration);
        Assert.Contains("Action_Type NVARCHAR(100) NOT NULL", migration);
        Assert.Contains("Created_At DATETIME2(0) NOT NULL", migration);
        Assert.Contains("ALTER TABLE dbo.TaskSprintAssignments ADD AddedAt DATETIME2(0) NULL", migration);
        Assert.Contains("ALTER TABLE dbo.TaskSprintAssignments ADD AddedBy INT NULL", migration);
        Assert.Contains("IX_Task_History_Task_Created", migration);
        Assert.Contains("IX_TaskNotes_Task", migration);
        Assert.Contains("IX_TaskSubTasks_Task", migration);
        Assert.Contains("UX_User_Principals_User_Principal", migration);
        Assert.Contains("COL_LENGTH(N'dbo.Products', N'ProductImageUrl') IS NULL", migration);
        Assert.Contains("COL_LENGTH(N'dbo.Tasks', N'CreatedBy') IS NULL", migration);
        Assert.Contains("COL_LENGTH(N'dbo.Tasks', N'UpdatedBy') IS NULL", migration);
        Assert.Contains("COL_LENGTH('dbo.Tasks', 'DeletedAt') IS NULL", compatibilityMigration);
        Assert.Contains("COL_LENGTH('dbo.Tasks', 'DeletedBy') IS NULL", compatibilityMigration);
        Assert.Contains("CREATE TABLE dbo.WebhookSubscriptions", compatibilityMigration);
        Assert.Contains("CREATE TABLE dbo.WebhookDeliveries", compatibilityMigration);
        Assert.Contains("IX_WebhookSubscriptions_Product_Event", compatibilityMigration);
        Assert.Contains("IX_WebhookDeliveries_Webhook_Created", compatibilityMigration);
        Assert.Contains("COL_LENGTH('dbo.Tasks', 'AssignedToUserId') IS NULL", assignmentCompatibilityMigration);
        Assert.Contains("COL_LENGTH('dbo.TaskSprintAssignments', 'DeletedAt') IS NULL", assignmentCompatibilityMigration);
        Assert.Contains("COL_LENGTH('dbo.TaskSprintAssignments', 'DeletedBy') IS NULL", assignmentCompatibilityMigration);
        Assert.Contains("IX_Tasks_AssignedToUserId", assignmentCompatibilityMigration);
        Assert.Contains("COL_LENGTH(N'dbo.ProductColumns', N'ColumnOrder') IS NULL", browserCompatibilityMigration);
        Assert.Contains("COL_LENGTH(N'dbo.TaskSprints', N'Goal') IS NULL", browserCompatibilityMigration);
        Assert.Contains("COL_LENGTH(N'dbo.Agents', N'Code') IS NULL", browserCompatibilityMigration);
        Assert.Contains("COL_LENGTH(N'dbo.Agents', N'Is_Active') IS NULL", browserCompatibilityMigration);
        Assert.Contains("CREATE TABLE dbo.TimeEntries", browserCompatibilityMigration);
        Assert.Contains("IX_ProductColumns_Product_Order", browserCompatibilityMigration);
        Assert.Contains("IX_TimeEntries_Product_Date", browserCompatibilityMigration);
        Assert.Contains("IX_TimeEntries_Task", browserCompatibilityMigration);
        Assert.Contains("COL_LENGTH(N'dbo.Agents', N'Is_Delete') IS NULL", assigneeCompatibilityMigration);
        Assert.Contains("IX_Agents_Assignable", assigneeCompatibilityMigration);
    }

    [Fact]
    public void Auth_controller_expires_legacy_refresh_cookies_before_path_scoped_cookie()
    {
        var root = FindRepositoryRoot();
        var controller = File.ReadAllText(Path.Combine(root, "Controllers", "AuthController.cs"));
        var methodStart = controller.IndexOf("private void ExpireRefreshTokenCookie()", StringComparison.Ordinal);
        Assert.True(methodStart >= 0);
        var methodEnd = controller.IndexOf("private void ExpireLegacyRefreshTokenCookies()", methodStart, StringComparison.Ordinal);
        Assert.True(methodEnd > methodStart);
        var method = controller.Substring(methodStart, methodEnd - methodStart);

        const string scopedDelete = "Response.Cookies.Delete(RefreshTokenCookieName, Browser.CookieScope(RefreshTokenCookiePath));";
        Assert.Contains("ExpireLegacyRefreshTokenCookies();", method);
        Assert.Contains(scopedDelete, method);
        Assert.True(method.IndexOf("ExpireLegacyRefreshTokenCookies();", StringComparison.Ordinal) < method.IndexOf(scopedDelete, StringComparison.Ordinal));
        Assert.Contains("RefreshTokenCookiePath = \"/api/auth\"", controller);
    }

    [Fact]
    public void Cookie_refresh_mutations_reject_untrusted_origins_before_token_mutation()
    {
        var root = FindRepositoryRoot();
        var authController = File.ReadAllText(Path.Combine(root, "Controllers", "AuthController.cs"));
        var adminController = File.ReadAllText(Path.Combine(root, "Controllers", "AdminAuthController.cs"));

        Assert.Contains("ValidateRefreshTokenMutationOrigin", authController);
        Assert.Contains("ValidateRefreshTokenMutationOrigin", adminController);
        Assert.Contains("request.Headers.Origin", File.ReadAllText(Path.Combine(root, "Controllers", "BrowserSessionPolicy.cs")));
        Assert.Contains("Browser.AllowsTokenMutation() ? null : StatusCode(403", authController);
        Assert.Contains("Browser.AllowsTokenMutation() ? null : StatusCode(403", adminController);
        Assert.True(
            authController.IndexOf(
                "ValidateRefreshTokenMutationOrigin();",
                StringComparison.Ordinal) < authController.IndexOf("_authService.RefreshTokenAsync", StringComparison.Ordinal));
        Assert.True(
            authController.LastIndexOf(
                "ValidateRefreshTokenMutationOrigin();",
                StringComparison.Ordinal) < authController.IndexOf("_authService.LogoutAsync", StringComparison.Ordinal));
        Assert.True(
            adminController.IndexOf(
                "ValidateRefreshTokenMutationOrigin();",
                StringComparison.Ordinal) < adminController.IndexOf("_authService.RefreshAsync", StringComparison.Ordinal));
        Assert.True(
            adminController.LastIndexOf(
                "ValidateRefreshTokenMutationOrigin();",
                StringComparison.Ordinal) < adminController.IndexOf("_authService.LogoutAsync", StringComparison.Ordinal));
    }

    [Fact]
    public void Cookie_refresh_mutations_reject_originless_cross_site_fetch_metadata()
    {
        var root = FindRepositoryRoot();
        var authController = File.ReadAllText(Path.Combine(root, "Controllers", "AuthController.cs"));
        var adminController = File.ReadAllText(Path.Combine(root, "Controllers", "AdminAuthController.cs"));

        // Both controllers ask the shared policy, which holds the rule.
        Assert.Contains("Browser.AllowsTokenMutation()", authController);
        Assert.Contains("Browser.AllowsTokenMutation()", adminController);
        var policy = File.ReadAllText(Path.Combine(root, "Controllers", "BrowserSessionPolicy.cs"));
        Assert.Contains("Sec-Fetch-Site", policy);
        Assert.Contains("cross-site", policy);
        Assert.Contains("string.IsNullOrWhiteSpace(origin) && IsExplicitCrossSiteFetch()", policy);
    }

    [Fact]
    public void Native_auth_endpoints_return_body_tokens_without_weakening_browser_cookie_routes()
    {
        var root = FindRepositoryRoot();
        var authController = File.ReadAllText(Path.Combine(root, "Controllers", "AuthController.cs"));

        Assert.Contains("[HttpPost(\"mobile/verify-login-otp\")]", authController);
        Assert.Contains("[HttpPost(\"mobile/refresh\")]", authController);
        Assert.Contains("[HttpPost(\"mobile/logout\")]", authController);
        Assert.Contains("ValidateNativePublicClientRequest", authController);
        Assert.Contains("Native auth endpoints do not accept browser-origin requests.", authController);
        Assert.Contains("SetRefreshTokenCookie(result.Value.RefreshToken);", authController);
        Assert.Contains("result.Value.RefreshToken = null;", authController);
        Assert.Contains("return result.Succeeded ? Ok(result.Value) : ToErrorResult(result);", authController);
    }

    private static string FindRepositoryRoot()
    {
        var configuredRoot = Environment.GetEnvironmentVariable("TASKRITE_REPOSITORY_ROOT");
        if (!string.IsNullOrWhiteSpace(configuredRoot) && File.Exists(Path.Combine(configuredRoot, "TaskRite.Api.sln")))
        {
            return configuredRoot;
        }

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "TaskRite.Api.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Could not locate TaskRite.Api.sln.");
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "taskrite-migrations-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
