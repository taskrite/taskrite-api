using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using TaskRite.TestIsolation;

namespace TaskRite.Api.IntegrationTests;

internal sealed class AcceptanceDatabase : IAsyncDisposable
{
    internal static string Master => DockerTestEnvironment.MasterConnection;

    public string Catalog { get; }
    public string Connection { get; }

    private AcceptanceDatabase(string name)
    {
        Catalog = name;
        Connection = new SqlConnectionStringBuilder(Master) { InitialCatalog = name }.ConnectionString;
    }

    internal static AcceptanceDatabase BorrowCanonicalFixture(string connection)
    {
        DockerTestEnvironment.Validate(connection);
        return new AcceptanceDatabase(new SqlConnectionStringBuilder(connection).InitialCatalog);
    }

    public Dictionary<string, string?> Settings() => new()
    {
        ["ConnectionStrings:Default"] = Connection,
        ["ConnectionStrings:Dashboard"] = Connection,
        ["Deployment:Mode"] = "SaaS",
        ["Messaging:Provider"] = "Direct",
        ["CalendarReminders:Enabled"] = "true",
        ["TaskDueDateReminders:Enabled"] = "true",
        ["SprintCompletion:Enabled"] = "false",
        ["CLOUDFLARE_TURN_ENABLED"] = "false"
    };

    public IConfiguration Configuration() => new ConfigurationBuilder().AddInMemoryCollection(Settings()).Build();

    public static async Task<AcceptanceDatabase> CreateAsync()
    {
        var lab = new AcceptanceDatabase("TaskRite_OlderSchemaFull_" + Guid.NewGuid().ToString("N") + "_Test");
        await using (var master = new SqlConnection(Master))
            await master.ExecuteAsync($"CREATE DATABASE [{lab.Catalog}] COLLATE Turkish_CI_AS");
        try
        {
            await using var sql = new SqlConnection(lab.Connection);
            foreach (var file in new[]
            {
                "older-schema/tables.sql", "older-schema/check-constraints.sql",
                "older-schema/audit-and-file-checks.sql", "older-schema/additional-tables.sql",
                "older-schema/seed.sql", "older-schema/auth-trigger.sql"
            })
                await sql.ExecuteAsync(await File.ReadAllTextAsync(DockerTestEnvironment.FixturePath(file)), commandTimeout: 90);
            await CurrentRuntimeFixture.CalendarClaimsAsync(sql);
            await CurrentRuntimeFixture.RemoteControlAsync(sql);
            await CurrentRuntimeFixture.ExecuteAsync(sql, "/work/database/migrations/0033_private_object_storage.sql");
            await CurrentRuntimeFixture.ExecuteAsync(sql, "/work/database/migrations/0048_cdn_object_deletion_outbox.sql");
            await CurrentRuntimeFixture.ExecuteAsync(sql, "/work/database/migrations/0064_chat_message_edit_delete.sql");
            await CurrentRuntimeFixture.ExecuteAsync(sql, "/work/database/migrations/0074_chat_message_pins_and_mutes.sql");
            await CurrentRuntimeFixture.ExecuteAsync(
                sql,
                "/work/database/migrations/0075_chat_group_description_and_thread_replies.sql");
            await CurrentRuntimeFixture.ExecuteAsync(sql, "/work/database/migrations/0085_product_soft_delete.sql");
            await sql.ExecuteAsync("""
                IF COL_LENGTH('dbo.Messages','SupportTicketId') IS NULL
                ALTER TABLE dbo.Messages ADD SupportTicketId int NULL;
                """); // From 0041.
            await sql.ExecuteAsync("UPDATE dbo.PlanFeatures SET IsEnabled=0 WHERE FeatureKey=N'Customer_Ticket'");
            await sql.ExecuteAsync("""
                CREATE VIEW dbo.vwCustomerTicketReporting AS
                SELECT c.Id CustomerId,c.ProductId,c.CompanyName,c.ContactName,c.ContactEmail,c.IsActive,
                 (SELECT COUNT(*) FROM dbo.CustomerTickets t WHERE t.CustomerId=c.Id AND t.IsDeleted=0) TotalTicketCount,
                 (SELECT COUNT(*) FROM dbo.CustomerTickets t WHERE t.CustomerId=c.Id AND t.IsDeleted=0 AND t.Status NOT IN('resolved','closed')) OpenTicketCount,
                 (SELECT MAX(m.CreatedAt) FROM dbo.CustomerTicketMessages m JOIN dbo.CustomerTickets t ON t.Id=m.TicketId WHERE t.CustomerId=c.Id AND t.IsDeleted=0) LastMessageAt
                FROM dbo.CustomerTicketCustomers c WHERE c.IsDeleted=0;
                """);
            return lab;
        }
        catch
        {
            await lab.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!Regex.IsMatch(Catalog, "^TaskRite_OlderSchemaFull_[a-f0-9]{32}_Test$"))
            throw new InvalidOperationException("Unowned catalog");
        SqlConnection.ClearAllPools();
        await using var master = new SqlConnection(Master);
        await master.ExecuteAsync($"ALTER DATABASE [{Catalog}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{Catalog}]");
    }
}
