using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Hubs;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Tasks;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

public sealed class TaskRoleAccessIntegrationTests : IClassFixture<SqlServerIntegrationFixture>
{
    private readonly SqlServerIntegrationFixture _fixture;
    public TaskRoleAccessIntegrationTests(SqlServerIntegrationFixture fixture) => _fixture = fixture;

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task OtherAndUnknownRolesCannotReadOrMutateTasks()
    {
        // The fixture validates the configured test catalog. Only a generated disposable catalog is changed.
        var database = "TaskRite_TaskRole_" + Guid.NewGuid().ToString("N") + "_Integration_Test";
        var builder = new SqlConnectionStringBuilder(_fixture.ConnectionString) { InitialCatalog = "master" };
        await using var master = new SqlConnection(builder.ConnectionString);
        await master.OpenAsync();
        await master.ExecuteAsync($"CREATE DATABASE [{database}]");
        try
        {
            builder.InitialCatalog = database;
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = builder.ConnectionString })
                .Build();
            await using var connection = new SqlConnection(builder.ConnectionString);
            await connection.OpenAsync();
            await connection.ExecuteAsync(@"
                CREATE TABLE dbo.Products (ID int PRIMARY KEY, Owner_User_ID int NULL, Manager_User_ID int NULL);
                CREATE TABLE dbo.ProductRoles (Id int PRIMARY KEY, [Key] nvarchar(100), IsActive bit);
                CREATE TABLE dbo.Product_Users (Product_ID int, User_ID int, RoleId int NULL, Role nvarchar(100), IS_DELETED bit NULL, Status int NULL);
                CREATE TABLE dbo.Tasks (Id int PRIMARY KEY, ProductId int, IsDeleted bit);
                -- The API remembers for a minute, for the whole process, that this table is missing.
                CREATE TABLE dbo.TaskOrderRanks (TaskId int, Scope varchar(16), ProductId int, [Rank] int);
                INSERT dbo.Products VALUES (10, 1, 9), (20, 3, NULL);
                INSERT dbo.ProductRoles VALUES (5, 'software_developer', 1), (15, 'other', 1), (16, 'unknown_role', 1), (17, 'software_developer', 0);
                INSERT dbo.Product_Users VALUES (10, 2, 5, 'DEVELOPER', 0, 1), (20, 3, 5, 'DEVELOPER', 0, 1);
                INSERT dbo.Tasks VALUES (100, 10, 0), (200, 20, 0);
            ");
            await connection.ExecuteAsync(
                "ALTER TABLE dbo.Products ADD Status bit NULL DEFAULT (1) WITH VALUES, Deleted_At datetime2(0) NULL");
            Assert.True(await TaskAccessPolicy.HasProductAccessAsync(connection, 10, 2));
            Assert.True(await TaskAccessPolicy.HasProductAccessAsync(connection, 10, 1));
            Assert.True(await TaskAccessPolicy.HasProductAccessAsync(connection, 10, 9));
            Assert.False(await TaskAccessPolicy.HasProductAccessAsync(connection, 10, 3));
            await connection.ExecuteAsync("UPDATE dbo.Product_Users SET RoleId = 15 WHERE Product_ID = 10 AND User_ID = 2");
            Assert.False(await TaskAccessPolicy.HasProductAccessAsync(connection, 10, 2));
            var detail = new TaskDetailQueryService(config, NullLogger<TaskDetailQueryService>.Instance);
            Assert.Equal(OperationErrorType.Forbidden, (await detail.GetTaskAsync(100, 2)).ErrorType);
            var list = new TaskListQueryService(config, NullLogger<TaskListQueryService>.Instance);
            Assert.Equal(OperationErrorType.Forbidden, (await list.GetTasksAsync(10, false, 2)).ErrorType);
            var comments = new TaskCommentService(config, new RecordingHubContext<GeneralHub>(), NullLogger<TaskCommentService>.Instance);
            Assert.Equal(
                OperationErrorType.Forbidden,
                (await comments.AddCommentAsync(100, 2, new AddCommentRequest { Author = "Other", Text = "must not persist" })).ErrorType);
            var notes = new TaskNoteService(config, NullLogger<TaskNoteService>.Instance);
            Assert.Equal(OperationErrorType.Forbidden, (await notes.GetNoteAsync(100, 2)).ErrorType);
            var history = new TaskHistoryService(config, NullLogger<TaskHistoryService>.Instance);
            Assert.Equal(OperationErrorType.Forbidden, (await history.GetHistoryAsync(100, 2)).ErrorType);
            var attachments = new TaskAttachmentService(config, NullLogger<TaskAttachmentService>.Instance);
            Assert.Equal(
                OperationErrorType.Forbidden,
                (await attachments.AddAttachmentAsync(
                    100,
                    2,
                    new AddAttachmentRequest { Name = "private", Url = "https://example.test/private" })).ErrorType);
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var workItems = new WorkItemAccessService(config, new ProductAccessService(config));
            Assert.False(await workItems.CanAccessTaskAsync(100, 2));
            Assert.True(await workItems.CanAccessTaskAsync(100, 1));
            Assert.False(await workItems.CanAccessTaskAsync(100, 3));
            foreach (var roleId in new[] { 16, 17, 999 })
            {
                await connection.ExecuteAsync("UPDATE dbo.Product_Users SET RoleId = @RoleId WHERE User_ID = 2", new { RoleId = roleId });
                Assert.False(await TaskAccessPolicy.HasProductAccessAsync(connection, 10, 2));
            }
            await connection.ExecuteAsync("UPDATE dbo.Product_Users SET RoleId = 5, Role = 'OTHER' WHERE User_ID = 2");
            Assert.True(await TaskAccessPolicy.HasProductAccessAsync(connection, 10, 2));
            Assert.True(await workItems.CanAccessTaskAsync(100, 2));
            Assert.False(await workItems.CanAccessTaskAsync(200, 2));
            await connection.ExecuteAsync("UPDATE dbo.Product_Users SET IS_DELETED = 1 WHERE User_ID = 2");
            Assert.False(await TaskAccessPolicy.HasProductAccessAsync(connection, 10, 2));
            await connection.ExecuteAsync("UPDATE dbo.Product_Users SET IS_DELETED = 0, Status = 0 WHERE User_ID = 2");
            Assert.False(await TaskAccessPolicy.HasProductAccessAsync(connection, 10, 2));
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await master.ExecuteAsync($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]");
        }
    }
}
