using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Infrastructure.Calls;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public sealed class BackgroundWorkerSqlTests
{
    [Fact]
    public async Task CalendarActualSqlDeliveryFailureRetriesAfterRestartWithoutDuplicateSuccessfulDelivery()
    {
        await using var database = await AcceptanceDatabase.CreateAsync();
        await using var sql = new SqlConnection(database.Connection);
        await sql.ExecuteAsync("""
            DECLARE @User int,@Product int,@Event int;
            INSERT dbo.Users(Username,Password,Mail,Role_ID,Is_Active,Is_Delete,Insert_Datetime,Name,Surname,IsEmailVerified)
             VALUES(N'test-calendar',N'synthetic-not-a-credential',N'calendar@example.invalid',1,1,0,SYSDATETIME(),
                 N'Synthetic',N'User',1);
            SET @User=SCOPE_IDENTITY();
            INSERT dbo.Products(Name,Description,Owner_User_ID,Manager_User_ID,Status)
            VALUES(N'Synthetic calendar',N'Synthetic',@User,@User,1);
            SET @Product=SCOPE_IDENTITY();
            INSERT dbo.CalendarEvents(ProductId,OwnerUserId,Title,StartDateTime,EndDateTime,CreatedBy,UpdatedBy)
             VALUES(@Product,@User,N'Synthetic event',DATEADD(hour,1,SYSUTCDATETIME()),DATEADD(hour,2,SYSUTCDATETIME()),@User,@User);
            SET @Event=SCOPE_IDENTITY();
            INSERT dbo.CalendarEventReminderDeliveries(CalendarEventId,UserId,ReminderMinutes,ReminderAtUtc,CreatedBy,UpdatedBy)
             VALUES(@Event,@User,10,DATEADD(minute,-1,SYSUTCDATETIME()),@User,@User);
            """);
        var outage = new RuntimeHost.DeliverySink { Fail = true };
        await using (var failed = await RuntimeHost.StartAsync(
            database,
            "Direct",
            configure: s => s.Replace(ServiceDescriptor.Singleton<INotificationDeliveryService>(outage))))
        {
            await RuntimeHost.Until(() => failed.Registry.Status("CalendarReminderBackgroundService") == "failed");
            await RuntimeHost.Until(async () => await sql.ExecuteScalarAsync<int>("""
                SELECT COUNT(*)
                FROM dbo.CalendarEventReminderDeliveries
                WHERE Status='Pending' AND RetryCount=1
                """) == 1);
            Assert.Equal(1, outage.Failures);
        }
        // Check the persisted backoff against persisted attempt time, not a wall-clock race.
        Assert.True(await sql.ExecuteScalarAsync<bool>("""
            SELECT CAST(CASE WHEN c.NextAttemptAtUtc>d.UpdatedAtUtc THEN 1 ELSE 0 END AS bit)
            FROM dbo.CalendarReminderClaimsV1 c
            JOIN dbo.CalendarEventReminderDeliveries d ON d.Id=c.DeliveryId
            """));
        // SQL uses SYSUTCDATETIME: shift only this owned fixture's deadline to
        // represent the two sides of the boundary, without changing the policy.
        await sql.ExecuteAsync("UPDATE dbo.CalendarReminderClaimsV1 SET NextAttemptAtUtc=CONVERT(datetime2,'9999-12-30T00:00:00')");
        await using (var beforeDue = await RuntimeHost.StartAsync(database, "Direct"))
        {
            await beforeDue.WaitWorkersAsync();
            Assert.Empty(beforeDue.Delivery.Notifications);
            Assert.Equal(0, beforeDue.Delivery.Emails);
            Assert.Equal(1, await sql.ExecuteScalarAsync<int>("""
                SELECT COUNT(*)
                FROM dbo.CalendarEventReminderDeliveries
                WHERE Status='Pending' AND RetryCount=1
                """));
        }
        await sql.ExecuteAsync("UPDATE dbo.CalendarReminderClaimsV1 SET NextAttemptAtUtc=DATEADD(second,-1,SYSUTCDATETIME())");
        await using (var recovered = await RuntimeHost.StartAsync(database, "Direct"))
        {
            await recovered.WaitWorkersAsync();
            Assert.Single(recovered.Delivery.Notifications);
            Assert.Equal(1, recovered.Delivery.Emails);
            Assert.Equal(1, await sql.ExecuteScalarAsync<int>("""
                SELECT COUNT(*)
                FROM dbo.CalendarEventReminderDeliveries
                WHERE Status='Sent' AND RetryCount=2 AND NotificationSentAtUtc IS NOT NULL
                AND EmailSentAtUtc IS NOT NULL
                """));
        }
        await using (var restarted = await RuntimeHost.StartAsync(database, "Direct"))
        {
            await restarted.WaitWorkersAsync();
            Assert.Empty(restarted.Delivery.Notifications);
            Assert.Equal(0, restarted.Delivery.Emails);
        }
    }

    [Fact]
    public async Task TaskReminderActualSqlCyclePersistsDedupeAcrossFullHostRestart()
    {
        await using var database = await AcceptanceDatabase.CreateAsync();
        await using var sql = new SqlConnection(database.Connection);
        await sql.ExecuteAsync("""
            DECLARE @User int,@Product int;
            INSERT dbo.Users(Username,Password,Mail,Role_ID,Is_Active,Is_Delete,Insert_Datetime,Name,Surname,IsEmailVerified)
             VALUES(N'test-user',N'synthetic-not-a-credential',N'user@example.invalid',1,1,0,SYSDATETIME(),N'Synthetic',N'User',1);
            SET @User=SCOPE_IDENTITY();
            INSERT dbo.Products(Name,Description,Owner_User_ID,Manager_User_ID,Status)
            VALUES(N'Synthetic product',N'Synthetic',@User,@User,1);
            SET @Product=SCOPE_IDENTITY();
            INSERT dbo.Tasks(ProductId,Title,Status,Priority,Assignee,DueDate,CreatedBy,CreatedAt)
             VALUES(@Product,N'Synthetic due task',N'open',N'medium',N'Synthetic',CONVERT(date,GETDATE()),@User,SYSUTCDATETIME());
            """);
        await using (var host = await RuntimeHost.StartAsync(database, "Direct"))
        {
            await host.WaitWorkersAsync();
            Assert.Single(host.Delivery.Notifications);
            Assert.Equal(1, await sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.TaskDueDateReminderLog"));
        }
        await using (var restarted = await RuntimeHost.StartAsync(database, "Direct"))
        {
            await restarted.WaitWorkersAsync();
            Assert.Empty(restarted.Delivery.Notifications);
            Assert.Equal(1, await sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.TaskDueDateReminderLog"));
        }
        await sql.ExecuteAsync("DELETE dbo.TaskDueDateReminderLog; UPDATE dbo.Products SET Deleted_At=SYSUTCDATETIME()");
        await using (var afterDeletion = await RuntimeHost.StartAsync(database, "Direct"))
        {
            await afterDeletion.WaitWorkersAsync();
            Assert.Empty(afterDeletion.Delivery.Notifications);
            Assert.Equal(0, await sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.TaskDueDateReminderLog"));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TurnConditionalHostUsesTestAnalyticsAndFailsClosedOnInitialFailure(bool fail)
    {
        await using var database = await AcceptanceDatabase.CreateAsync();
        var analytics = new Analytics { Fail = fail };
        var turn = new Turn();
        var settings = new Dictionary<string, string?>
        {
            ["CLOUDFLARE_TURN_ENABLED"] = "true",
            ["CLOUDFLARE_TURN_KEY_ID"] = "synthetic-test-key",
            ["CLOUDFLARE_TURN_API_TOKEN"] = "synthetic-test-token",
            ["CLOUDFLARE_ACCOUNT_ID"] = new string('a', 32),
            ["CLOUDFLARE_ANALYTICS_API_TOKEN"] = "synthetic-analytics-token",
            ["TASKRITE_CALLS_QUOTA_PERIOD_CONFIRMED"] = "true",
            ["TASKRITE_CALLS_QUOTA_TURN_ONLY_ACCOUNT_CONFIRMED"] = "true",
            ["TASKRITE_CALLS_QUOTA_PERIOD_ANCHOR_UTC"] = DateTime.UtcNow.ToString("yyyy-MM-01'T'00:00:00'Z'")
        };
        await using var host = await RuntimeHost.StartAsync(database, "Direct", settings, s =>
        {
            s.Replace(ServiceDescriptor.Singleton<ICloudflareUsageClient>(analytics));
            s.Replace(ServiceDescriptor.Singleton<ITurnClient>(turn));
        });
        await host.WaitWorkersAsync();
        await RuntimeHost.Until(() => analytics.Attempts > 0);
        Assert.Equal(fail ? "failed" : "succeeded", host.Registry.Status("CallQuotaSync"));
        Assert.Equal(!fail, host.App.Services.GetRequiredService<CallQuotaPolicy>().Availability.Enabled);
        Assert.Equal(0, turn.Attempts); // Idle health/worker probes never issue relay credentials.
    }

    [Fact]
    public async Task CdnActualCycleRemovesOnlyEligibleOwnedOrphansAndSqlFailureIsObserved()
    {
        await using var database = await AcceptanceDatabase.CreateAsync();
        string orphan = "", recent = "", legacy = "";
        await using (var host = await RuntimeHost.StartAsync(database, "Direct", initializeStorage: root =>
        {
            var directory = Path.Combine(root, "uploads", "tasks", "1");
            Directory.CreateDirectory(directory);
            orphan = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(orphan, "synthetic");
            File.SetLastWriteTimeUtc(orphan, DateTime.UtcNow.AddDays(-2));
            recent = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(recent, "synthetic");
            legacy = Path.Combine(directory, "legacy.txt");
            File.WriteAllText(legacy, "synthetic");
            File.SetLastWriteTimeUtc(legacy, DateTime.UtcNow.AddDays(-2));
        }))
        {
            await host.WaitWorkersAsync();
            Assert.False(File.Exists(orphan));
            Assert.True(File.Exists(recent));
            Assert.True(File.Exists(legacy));
        }
        await using var sql = new SqlConnection(database.Connection);
        await sql.ExecuteAsync("EXEC sys.sp_rename N'dbo.CDN_Files.File_Path',N'SyntheticUnavailablePath',N'COLUMN';");
        try
        {
            await using var broken = await RuntimeHost.StartAsync(database, "Direct");
            await RuntimeHost.Until(() => broken.Registry.Status("CdnUploadRecovery") == "failed");
        }
        finally
        {
            await sql.ExecuteAsync("EXEC sys.sp_rename N'dbo.CDN_Files.SyntheticUnavailablePath',N'File_Path',N'COLUMN';");
        }
        await using var restarted = await RuntimeHost.StartAsync(database, "Direct");
        await restarted.WaitWorkersAsync();
    }

    private sealed class Analytics : ICloudflareUsageClient
    {
        public bool Fail;
        public int Attempts;

        public Task<CallUsageMeasurement> ReadAsync(CallUsagePeriod period, CancellationToken ct)
        {
            Interlocked.Increment(ref Attempts);
            return Fail
                ? Task.FromException<CallUsageMeasurement>(new IOException("Synthetic analytics outage"))
                : Task.FromResult(new CallUsageMeasurement(period, 0, 0, DateTimeOffset.UtcNow));
        }
    }

    private sealed class Turn : ITurnClient
    {
        public int Attempts;

        public Task<TurnCredentials> GenerateAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref Attempts);
            throw new InvalidOperationException("Health must not issue credentials");
        }

        public Task RevokeAsync(string name, CancellationToken ct) => Task.CompletedTask;
    }
}
