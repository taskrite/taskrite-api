using Dapper;
using Microsoft.Data.SqlClient;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.DeliveryControl.Models;
using TaskRite.Api.Application.SupportTickets.Models;
using TaskRite.Api.Infrastructure.DeliveryControl;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

// Uses only temporary tables through the existing owned SQL fixture. Does not apply schema drafts.
public sealed class DeliveryRiskClassificationSqlTests(SqlServerIntegrationFixture fixture) : IClassFixture<SqlServerIntegrationFixture>
{
    [Fact]
    public async Task RealQueryKeepsGlobalKpisAcrossPagesAndFiltersAndIncludesUndatedWork()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var c = await fixture.OpenConnectionAsync();
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync();
        var title = await c.ExecuteScalarAsync<string>("SELECT Title FROM Tasks WHERE Id=@id", new { id = data.ExistingTaskId }, tx);
        Assert.Null(await c.ExecuteScalarAsync<DateTime?>("SELECT DueDate FROM Tasks WHERE Id=@id", new { id = data.ExistingTaskId }, tx));
        // A customized label and duplicate profile must not change canonical risk or multiply work identities.
        await c.ExecuteAsync("""
            UPDATE ProductColumns
            SET ColumnLabel='Blocked'
            WHERE Id=@column;
            INSERT User_Profiles(User_ID,Name,Surname,Mail)
            VALUES(@user,'Additional profile','Synthetic','synthetic@fixture.invalid')
            """, new { column = data.TodoColumnId, user = data.UserAId }, tx);
        async Task<DeliveryControlResponse> Run(int page, string signal = "all")
            => await DeliveryControlQuery.ExecuteAsync(c, tx, data.ProductAId, data.UserAId, [],
              new Dictionary<string, SupportTicketSlaPolicy>(),
              new() { Page = page, PageSize = 1, Search = title, Signal = signal }, TurkeyTime.Now, InstallationTimeZone.Utc, [], default);
        var first = await Run(1);
        var second = await Run(2);
        var filtered = await Run(1, "overdue");
        Assert.Equal(1, first.Summary.ActiveWork.Total);
        Assert.Equal(first.Summary.ActiveWork.Total, second.Summary.ActiveWork.Total);
        Assert.Equal(first.Summary.ActiveWork.Total, filtered.Summary.ActiveWork.Total);
        Assert.Single(first.Items.Items);
        Assert.Empty(second.Items.Items);
        Assert.Empty(filtered.Items.Items);
        Assert.Equal(0, first.Summary.DueSoon.Total);
        Assert.Equal(0, first.Summary.Overdue.Total);
        Assert.Equal(0, first.Summary.Blocked.Total);
        await tx.RollbackAsync();
    }

    [Fact]
    public async Task ClassificationUsesCanonicalEvidenceAndKeepsOverlapsAndNulls()
    {
        await using var c = await fixture.OpenConnectionAsync();
        var rows = (await c.QueryAsync<Result>("""
            CREATE TABLE #Base(WorkType nvarchar(16),Id int,CanonicalStatus nvarchar(64),DueDate datetime2,
              FirstResponseBreached bit,ResolutionBreached bit,LastActivityAt datetime2,SlaState nvarchar(32),SlaPercentage int,
              FirstResponseAt datetime2,FirstResponseDueAt datetime2,ResolutionDueAt datetime2,FirstMinutes int,
              TargetAt datetime2,Priority nvarchar(16));
            INSERT #Base(WorkType,Id,CanonicalStatus,DueDate,LastActivityAt,TargetAt,Priority) VALUES
              ('Task',1,'blocked',DATEADD(day,-1,@Now),DATEADD(day,-10,@Now),DATEADD(day,-1,@Now),'high'),
              ('Task',2,'open',NULL,NULL,NULL,'low'),
              ('Task',3,'review',DATEADD(hour,2,@Now),NULL,DATEADD(hour,2,@Now),'medium'),
              ('Task',4,'open',DATEADD(day,2,@Now),NULL,DATEADD(day,2,@Now),'medium');
            INSERT #Base(WorkType,Id,CanonicalStatus,FirstResponseBreached,ResolutionBreached,SlaState,SlaPercentage,
                FirstResponseAt,FirstResponseDueAt,ResolutionDueAt,FirstMinutes,TargetAt,Priority)
              VALUES('Ticket',1,'open',1,0,'active',20,@Now,DATEADD(hour,-1,@Now),DATEADD(day,1,@Now),60,DATEADD(day,1,@Now),'high'),
                    ('Ticket',2,'open',1,0,'active',20,NULL,DATEADD(hour,-1,@Now),DATEADD(day,1,@Now),60,DATEADD(hour,-1,@Now),'high'),
                    ('Ticket',3,'open',1,1,'active',100,@Now,DATEADD(hour,-2,@Now),DATEADD(hour,-1,@Now),60,DATEADD(hour,-1,@Now),'high'),
                    ('Ticket',4,'open',NULL,NULL,'unknown',NULL,NULL,NULL,NULL,0,NULL,'high');
            """
                + DeliveryRiskSql.Classify
                + "SELECT Id,WorkType,PrimarySignal,SignalsJson,Assessment FROM #Delivery ORDER BY "
                + DeliveryRiskSql.Order,
            new
            {
                Now = new DateTime(2026, 11, 8, 12, 0, 0),
                LocalNow = new DateTime(2026, 11, 8, 12, 0, 0),
                Window = 1,
                StaleDays = 7
            })).ToArray();
        Assert.Equal("overdue", rows[0].PrimarySignal);
        Assert.Equal("dueSoon", Assert.Single(rows.Where(x => x.WorkType == "Ticket" && x.Id == 1)).PrimarySignal);
        Assert.All(rows.Where(x => x.WorkType == "Ticket" && x.Id is 2 or 3), row => Assert.Equal("overdue", row.PrimarySignal));
        Assert.Equal("partial", Assert.Single(rows.Where(x => x.WorkType == "Ticket" && x.Id == 4)).Assessment);
        var blocked = Assert.Single(rows.Where(x => x.WorkType == "Task" && x.Id == 1));
        Assert.Equal("[\"overdue\",\"blocked\",\"stale\"]", blocked.SignalsJson);
        Assert.Contains(rows, x => x.Id == 2 && x.PrimarySignal == "onTrack" && x.Assessment == "partial");
        Assert.Contains(rows, x => x.Id == 3 && x.PrimarySignal == "needsReview" && x.SignalsJson.Contains("dueSoon"));
        Assert.Contains(rows, x => x.WorkType == "Task" && x.Id == 4 && x.PrimarySignal == "onTrack");
    }

    private sealed class Result
    {
        public int Id { get; set; }
        public string WorkType { get; set; } = "";
        public string PrimarySignal { get; set; } = "";
        public string SignalsJson { get; set; } = "";
        public string Assessment { get; set; } = "";
    }
}
