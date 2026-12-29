using System.Data.Common;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Infrastructure.Common.Observability;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Common.HealthChecks;

public sealed class SchemaMigrationHealthCheck : IHealthCheck
{
    public static IReadOnlyList<CriticalSchemaObject> CriticalSchemaContract { get; } = new[]
    {
        new("dbo.Users", "ID", "Username"),
        new("dbo.Accounts", "Id", "OwnerUserId", "BillingCurrency"),
        new("dbo.AccountUsers", "AccountId", "UserId", "Role", "IsDeleted"),
        new("dbo.Products", "ID", "AccountId", "ProductImageUrl", "Deleted_At"),
        new("dbo.System_Admin_Users", "Id", "Username", "Email", "PasswordHash", "IsActive", "MfaEnabled", "MfaSecretProtected"),
        new("dbo.System_Admin_RefreshTokens", "AdminUserId", "TokenHash", "ExpiresAtUtc", "IsRevoked"),
        new("dbo.Password_Reset_Tokens", "ID", "User_ID", "Email", "Code", "Expires_At", "Is_Code_Used", "Reset_Token", "Is_Reset_Used", "CodeFingerprint", "ResetTokenFingerprint"),
        new("dbo.Product_Users", "Product_ID", "User_ID", "Status", "Role"),
        new("dbo.Product_User_Permissions", "Product_ID", "User_ID", "Can_Delete_Tasks", "Can_Manage_Sprints", "Can_Edit_Other_Tasks", "Can_Access_Delivery_Control", "Can_Assign_Support_Tickets", "Created_By", "Updated_By", "Created_At", "Updated_At"),
        new("dbo.ProductColumns", "Id", "ProductId", "ColumnName", "ColumnLabel", "ColumnOrder", "Icon", "Color", "Status", "IsDefault", "IsDeleted", "CreatedAt", "UpdatedAt", "DeletedAt", "DeletedBy"),
        new("dbo.Tasks", "Id", "ProductId", "CreatedBy", "UpdatedBy", "CompletionAt", "DeletedAt", "DeletedBy", "AssignedToUserId"),
        new("dbo.Task_History", "Task_ID", "Action_Type", "Created_At"),
        new("dbo.TaskNotes", "TaskId", "Note", "CreatedAt", "IsDeleted"),
        new("dbo.TaskSubTasks", "TaskId", "Title", "IsCompleted", "CreatedAt", "CompletedBy"),
        new("dbo.TaskSprints", "Id", "ProductId", "Name", "Goal", "Status", "StartDate", "EndDate", "IsDeleted", "CreatedAt"),
        new("dbo.TaskSprintAssignments", "TaskId", "SprintId", "AddedAt", "AddedBy", "DeletedAt", "DeletedBy"),
        new("dbo.TimeEntries", "Id", "ProductId", "Project", "Task", "Category", "Hours", "Date", "Notes", "DeveloperId", "StartTime", "EndTime", "CreatedBy", "CreatedAt", "UpdatedAt", "IsDeleted", "TaskId"),
        new("dbo.User_Principals", "User_ID", "Principal_ID", "Principal_Type", "Is_Active"),
        new("dbo.Support_Tickets", "ID", "Product_ID", "Title", "Status", "Priority", "Created_At", "Updated_At", "Completed_At", "Is_Deleted"),
        new("dbo.Support_Ticket_History", "Ticket_ID", "Action_Type", "Actor_User_ID", "Actor_Name", "Actor_Department", "Notes", "Created_At"),
        new("dbo.Support_Ticket_Responses", "Ticket_ID", "Content", "Created_By", "Created_At", "Is_Deleted"),
        new("dbo.Support_Ticket_Attachments", "Ticket_ID", "File_Name", "File_Size", "File_Url", "Created_At", "Is_Deleted"),
        new("dbo.ChatGroups", "Id", "ProductId"),
        new("dbo.ChatMessages", "Id", "GroupId"),
        new("dbo.Messages", "Message_ID", "User_ID", "Title", "Content", "Category", "Is_Read", "Created_Date", "Action_URL", "Icon", "Read_Date"),
        new("dbo.CDN_Files", "ID", "Product_ID", "File_Size", "Is_Deleted", "Deleted_At", "UploadRequestId"),
        new("dbo.System_Admin_ErrorEvents", "Id", "Endpoint", "Message", "TraceId"),
        new("dbo.Plans", "Id", "Code", "Name", "PriceMonthlyDecimal", "Currency"),
        new("dbo.PlanFeatures", "PlanId", "FeatureKey", "IsEnabled", "LimitValue"),
        new("dbo.PlanPrices", "PlanId", "Currency", "Amount", "BillingPeriod", "IsActive"),
        new("dbo.Subscriptions", "Id", "AccountId", "PlanId", "Status", "CurrentPeriodStart"),
        new("dbo.SubscriptionEvents", "SubscriptionId", "AccountId", "EventType", "PayloadJson"),
        new("dbo.BillingPayments", "AccountId", "PlanId", "PlanName", "BillingPeriod", "Amount", "Currency", "Status", "ProviderReference"),
        new("dbo.BillingProfiles", "Id", "AccountId", "ProfileName", "BillingType", "Email", "TaxNumberEncrypted", "TaxNumberLookupHash", "IsDefault", "IsDeleted"),
        new("dbo.CheckoutSessions", "Id", "AccountId", "Currency", "Status", "ExpiresAt"),
        new("dbo.CartItems", "Id", "CartId", "PlanId", "PlanCode", "BillingInterval", "Quantity"),
        new("dbo.Orders", "Id", "AccountId", "OrderNumber", "Status", "Currency", "GrandTotal", "BillingProfileId", "ProviderCode", "ProviderReference", "IdempotencyKey", "PaidAtUtc", "UpdatedAt"),
        new("dbo.OrderItems", "Id", "OrderId", "PlanId", "PlanCode", "BillingInterval", "Quantity", "Total"),
        new("dbo.OrderBillingSnapshots", "OrderId", "BillingType", "RecipientName", "Email", "TaxNumberEncrypted", "TaxNumberLookupHash"),
        new("dbo.PaymentProviders", "Code", "DisplayName", "Description", "IsEnabled", "IsConfigured"),
        new CriticalSchemaObject("dbo.PaymentCallbackEvents", "Provider", "ProviderEventId", "ProviderReference", "OrderId", "EventType", "Amount", "Currency", "Result", "ProcessedAtUtc")
    };

    private readonly IConfiguration _configuration;
    private readonly ILogger<SchemaMigrationHealthCheck> _logger;
    private readonly TaskRiteMetrics _metrics;
    private readonly IMigrationHistoryVerifier? _historyVerifier;

    public SchemaMigrationHealthCheck(IConfiguration configuration, ILogger<SchemaMigrationHealthCheck> logger, TaskRiteMetrics metrics, IMigrationHistoryVerifier? historyVerifier = null)
    {
        _configuration = configuration;
        _logger = logger;
        _metrics = metrics;
        _historyVerifier = historyVerifier;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var result = await CheckMigrationHistoryAsync(cancellationToken);
        _metrics.RecordHealthCheck("schema", result.Status.ToString());
        return result;
    }

    /// <summary>The configured directory, or the one that is published next to the API.</summary>
    private string MigrationsDirectory()
    {
        var configured = _configuration["Database:Readiness:MigrationsDirectory"];
        if (!string.IsNullOrWhiteSpace(configured))
            return configured;
        return TaskRiteDatabase.ProviderOf(_configuration) == DatabaseProvider.PostgreSql
            ? Path.Combine(AppContext.BaseDirectory, "database", "postgresql", "migrations")
            : Path.Combine(AppContext.BaseDirectory, "database", "migrations");
    }

    private async Task<HealthCheckResult> CheckMigrationHistoryAsync(CancellationToken cancellationToken)
    {
        var expectedMigration = ResolveExpectedMigrationId(MigrationsDirectory());
        if (string.IsNullOrWhiteSpace(expectedMigration))
            return HealthCheckResult.Unhealthy("Database schema expected migration could not be determined.");

        var database = TaskRiteDatabase.Find(_configuration, "Default") ?? TaskRiteDatabase.Find(_configuration, "Dashboard");
        if (database is null)
            return HealthCheckResult.Unhealthy("No database connection string is configured.");

        try
        {
            await using var connection = database.CreateConnection();
            await connection.OpenAsync(cancellationToken);
            var currentMigration = await ReadCurrentMigrationAsync(connection, cancellationToken);
            var missingSchemaItems = await FindMissingCriticalSchemaItemsAsync(connection, cancellationToken);
            var evaluation = Evaluate(currentMigration, expectedMigration, missingSchemaItems);
            if (!evaluation.IsHealthy)
            {
                _logger.LogWarning(
                    "Database schema readiness check failed. CurrentMigration={CurrentMigration} ExpectedMigration={ExpectedMigration} MissingSchemaItems={MissingSchemaItems}",
                    currentMigration ?? "(none)",
                    expectedMigration,
                    missingSchemaItems.Count == 0 ? "(none)" : string.Join(", ", missingSchemaItems));
                return HealthCheckResult.Unhealthy(evaluation.Description);
            }

            if (_historyVerifier is null)
                throw new InvalidOperationException("The migration history verifier is unavailable.");
            await _historyVerifier.VerifyAsync(database,
                MigrationsDirectory(),
                cancellationToken);
            return HealthCheckResult.Healthy(evaluation.Description);
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Database schema readiness check failed.", FailureCode.Of(ex));
            return HealthCheckResult.Unhealthy("Database schema readiness check failed.");
        }
    }

    private static async Task<string?> ReadCurrentMigrationAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            await using var command = connection.CreateCommand("SELECT MAX(MigrationId) FROM dbo.SchemaMigrations");
            command.CommandTimeout = 3;
            return await command.ExecuteScalarAsync(cancellationToken) as string;
        }
        catch (DbException error) when (error.IsMissingObject())
        {
            return null;
        }
    }

    public static SchemaMigrationEvaluation Evaluate(string? currentMigration, string expectedMigration)
        => Evaluate(currentMigration, expectedMigration, Array.Empty<string>());

    public static SchemaMigrationEvaluation Evaluate(string? currentMigration, string expectedMigration, IReadOnlyCollection<string> missingCriticalSchemaItems)
    {
        if (string.IsNullOrWhiteSpace(currentMigration))
        {
            return new(false, "Database schema is not initialized. Run TaskRite database migrations.");
        }

        if (string.CompareOrdinal(currentMigration, expectedMigration) < 0)
        {
            return new(false, "Database schema is out of date. Run TaskRite database migrations.");
        }

        if (missingCriticalSchemaItems.Count > 0)
        {
            return new(false, "Database schema is missing required objects or columns. Run TaskRite database migrations.");
        }

        return new(true, "Database schema is compatible.");
    }

    internal static async Task<IReadOnlyList<string>> FindMissingCriticalSchemaItemsAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        var missing = new List<string>();

        foreach (var schemaObject in CriticalSchemaContract)
        {
            await using var tableCommand = connection.CreateCommand();
            tableCommand.CommandTimeout = 3;
            tableCommand.CommandText = "SELECT CASE WHEN OBJECT_ID(@TableName, N'U') IS NULL THEN 0 ELSE 1 END;";
            tableCommand.AddParameter("@TableName", schemaObject.TableName);

            var tableExists = Convert.ToInt32(await tableCommand.ExecuteScalarAsync(cancellationToken)) == 1;
            if (!tableExists)
            {
                missing.Add(schemaObject.TableName);
                continue;
            }

            foreach (var column in schemaObject.RequiredColumns)
            {
                await using var columnCommand = connection.CreateCommand();
                columnCommand.CommandTimeout = 3;
                columnCommand.CommandText = "SELECT CASE WHEN COL_LENGTH(@TableName, @ColumnName) IS NULL THEN 0 ELSE 1 END;";
                columnCommand.AddParameter("@TableName", schemaObject.TableName);
                columnCommand.AddParameter("@ColumnName", column);

                var columnExists = Convert.ToInt32(await columnCommand.ExecuteScalarAsync(cancellationToken)) == 1;
                if (!columnExists)
                {
                    missing.Add($"{schemaObject.TableName}.{column}");
                }
            }
        }

        return missing;
    }

    private string? ResolveExpectedMigrationId(string migrationsDirectory)
    {
        var configured = _configuration["Database:ExpectedSchemaMigration"];
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured.Trim();
        }

        if (!Directory.Exists(migrationsDirectory))
        {
            return null;
        }

        return Directory.EnumerateFiles(migrationsDirectory, "*.sql", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .LastOrDefault();
    }
}

public sealed record SchemaMigrationEvaluation(bool IsHealthy, string Description);

public sealed record CriticalSchemaObject(string TableName, params string[] RequiredColumns);
