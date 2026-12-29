using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.Data.SqlClient;
using TaskRite.Api.Application.Security;

namespace TaskRite.Api.IntegrationTests;

public sealed class MobileTaskManagementFixture : IAsyncDisposable
{
    private readonly SqlServerIntegrationFixture _fixture;
    private readonly List<int> _taskIds = new();
    private readonly List<int> _productIds = new();
    private readonly List<int> _accountIds = new();
    private readonly List<int> _userIds = new();
    private readonly List<int> _principalIds = new();
    private readonly List<int> _userPrincipalIds = new();
    private readonly List<int> _columnIds = new();

    private MobileTaskManagementFixture(SqlServerIntegrationFixture fixture, string runKey)
    {
        _fixture = fixture;
        RunKey = runKey;
    }

    public string RunKey { get; }
    public string Password => "TaskRite.Mobile.E2E.2026!";
    public string UserAUsername => $"{RunKey}_mobile_a";
    public string UserBUsername => $"{RunKey}_mobile_b";
    public string OutsiderUsername => $"{RunKey}_outsider";
    public int UserAId { get; private set; }
    public int UserBId { get; private set; }
    public int OutsiderUserId { get; private set; }
    public int UserAPrincipalId { get; private set; }
    public int UserBPrincipalId { get; private set; }
    public int ProductAId { get; private set; }
    public int ProductBId { get; private set; }
    public int TodoColumnId { get; private set; }
    public int DoneColumnId { get; private set; }
    public int ExistingTaskId { get; private set; }

    public static async Task<MobileTaskManagementFixture> CreateAsync(SqlServerIntegrationFixture fixture)
    {
        await fixture.AssertSafeSchemaAsync();
        var runKey = "it_mobile_" + Guid.NewGuid().ToString("N")[..10];
        var scope = new MobileTaskManagementFixture(fixture, runKey);
        await scope.SeedAsync();
        return scope;
    }

    public async Task<int> CountTaskCommentsAsync(int taskId)
    {
        await using var connection = await _fixture.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<int>(
            "SELECT COUNT(1) FROM dbo.TaskComments WHERE TaskId = @TaskId",
            new { TaskId = taskId });
    }

    public async Task<int> CountSubTasksAsync(int taskId)
    {
        await using var connection = await _fixture.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<int>(
            "SELECT COUNT(1) FROM dbo.TaskSubTasks WHERE TaskId = @TaskId",
            new { TaskId = taskId });
    }

    public async Task<int> CountTaskHistoryAsync(int taskId)
    {
        await using var connection = await _fixture.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<int>(
            "SELECT COUNT(1) FROM dbo.Task_History WHERE Task_ID = @TaskId",
            new { TaskId = taskId });
    }

    public async Task<bool> IsRefreshTokenRevokedAsync(string refreshToken)
    {
        await using var connection = await _fixture.OpenConnectionAsync();
        var tokenHash = HashRefreshToken(refreshToken);
        return await connection.ExecuteScalarAsync<bool>(
            "SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.RefreshTokens WHERE Token = @Token AND IsRevoked = 1) THEN 1 ELSE 0 END AS bit)",
            new { Token = tokenHash });
    }

    private async Task SeedAsync()
    {
        await using var connection = await _fixture.OpenConnectionAsync();
        await EnsureReferenceDataAsync(connection);

        UserAId = await InsertUserAsync(connection, "mobile_a");
        UserBId = await InsertUserAsync(connection, "mobile_b");
        OutsiderUserId = await InsertUserAsync(connection, "outsider");
        UserAPrincipalId = await InsertPrincipalAsync(connection, UserAId, "Mobile User A");
        UserBPrincipalId = await InsertPrincipalAsync(connection, UserBId, "Mobile User B");

        var accountAId = await InsertAccountAsync(connection, UserAId, "account-a");
        var accountBId = await InsertAccountAsync(connection, OutsiderUserId, "account-b");
        ProductAId = await InsertProductAsync(connection, accountAId, UserAId, "product-a");
        ProductBId = await InsertProductAsync(connection, accountBId, OutsiderUserId, "product-b");

        await InsertProductUserAsync(connection, ProductAId, UserAId, roleId: 1, role: "CTO");
        await InsertProductUserAsync(connection, ProductAId, UserBId, roleId: 5, role: "DEVELOPER");
        await InsertProductUserAsync(connection, ProductBId, OutsiderUserId, roleId: 1, role: "CTO");

        TodoColumnId = await InsertColumnAsync(connection, ProductAId, "todo", "Todo", 0, "todo");
        await InsertColumnAsync(connection, ProductAId, "inprogress", "In Progress", 1, "inprogress");
        DoneColumnId = await InsertColumnAsync(connection, ProductAId, "done", "Done", 2, "done");
        await InsertColumnAsync(connection, ProductBId, "todo", "Todo", 0, "todo");

        ExistingTaskId = await InsertTaskAsync(connection, ProductAId, TodoColumnId, UserAPrincipalId, UserAId, "existing");
        await InsertTaskCommentAsync(connection, ExistingTaskId, UserAPrincipalId, "Seed comment");
        await InsertSubTaskAsync(connection, ExistingTaskId, UserAId, "Seed subtask");
        await InsertTaskHistoryAsync(connection, ExistingTaskId, UserAId, "Seeded");
    }

    private static async Task EnsureReferenceDataAsync(SqlConnection connection)
    {
        await connection.ExecuteAsync(@"
            MERGE dbo.ProductRoles AS target
            USING (VALUES
                (1, 'cto', 'CTO', 'Can manage product members.', 1, 1, 1, 10),
                (5, 'software_developer', 'Software Developer', 'Regular product member.', 0, 0, 0, 50)
            ) AS source (Id, [Key], [Name], [Description], CanManageMembers, CanAccessDeliveryControl, CanAccessBilling, SortOrder)
            ON target.Id = source.Id
            WHEN MATCHED THEN
                UPDATE SET [Key] = source.[Key], [Name] = source.[Name], IsActive = 1
            WHEN NOT MATCHED THEN
                INSERT (Id, [Key], [Name], [Description], CanManageMembers, CanAccessDeliveryControl, CanAccessBilling, SortOrder, IsActive)
                VALUES (source.Id, source.[Key], source.[Name], source.[Description], source.CanManageMembers, source.CanAccessDeliveryControl, source.CanAccessBilling, source.SortOrder, 1);");

        await connection.ExecuteAsync(@"
            UPDATE dbo.Smtp_Settings
            SET Host = 'localhost',
                Port = 1025,
                Enable_Ssl = 0
            WHERE Host = 'integration-mail-sink.local'
              AND Is_Active = 1
              AND Is_Deleted = 0;

            IF NOT EXISTS (SELECT 1 FROM dbo.Smtp_Settings WHERE Host = 'localhost' AND Port = 1025 AND Is_Active = 1 AND Is_Deleted = 0)
            BEGIN
                INSERT INTO dbo.Smtp_Settings (Host, Port, Username, Password, Enable_Ssl, From_Email, From_Name, Is_Active, Is_Deleted)
                VALUES ('localhost', 1025, 'integration', 'integration', 0, 'noreply@example.test', 'TaskRite Integration', 1, 0);
            END");
    }

    private async Task<int> InsertUserAsync(SqlConnection connection, string suffix)
    {
        var username = $"{RunKey}_{suffix}";
        var userId = await connection.ExecuteScalarAsync<int>(@"
            INSERT INTO dbo.Users
                (Username, Password, Mail, Role_ID, Is_Active, Is_Delete, Insert_Datetime, Name, Surname, IsEmailVerified)
            VALUES
                (@Username, @Password, @Mail, 1, 1, 0, SYSDATETIME(), @Name, 'Integration', 1);
            SELECT CAST(SCOPE_IDENTITY() AS int);",
            new
            {
                Username = username,
                Password = PasswordHasher.HashPassword(Password),
                Mail = $"{username}@example.test",
                Name = suffix
            });

        _userIds.Add(userId);
        await connection.ExecuteAsync(@"
            INSERT INTO dbo.User_Profiles (User_ID, Name, Surname, Mail)
            VALUES (@UserId, @Name, 'Integration', @Mail);",
            new { UserId = userId, Name = suffix, Mail = $"{username}@example.test" });
        return userId;
    }

    private async Task<int> InsertPrincipalAsync(SqlConnection connection, int userId, string displayName)
    {
        var principalId = await connection.ExecuteScalarAsync<int>(@"
            INSERT INTO dbo.Principals (Principal_Type, User_ID, Agent_ID, Display_Name, Is_Active, Insert_Datetime)
            VALUES ('USER', @UserId, NULL, @DisplayName, 1, SYSDATETIME());
            SELECT CAST(SCOPE_IDENTITY() AS int);",
            new { UserId = userId, DisplayName = displayName });
        _principalIds.Add(principalId);

        var userPrincipalId = await connection.ExecuteScalarAsync<int>(@"
            INSERT INTO dbo.User_Principals (User_ID, Principal_ID, Principal_Type, Is_Active)
            VALUES (@UserId, @PrincipalId, 'USER', 1);
            SELECT CAST(SCOPE_IDENTITY() AS int);",
            new { UserId = userId, PrincipalId = principalId });
        _userPrincipalIds.Add(userPrincipalId);
        return principalId;
    }

    private async Task<int> InsertAccountAsync(SqlConnection connection, int ownerUserId, string suffix)
    {
        var accountId = await connection.ExecuteScalarAsync<int>(@"
            INSERT INTO dbo.Accounts (Name, Slug, OwnerUserId, DeploymentType, Status)
            VALUES (@Name, @Slug, @OwnerUserId, 'SaaS', 'active');
            SELECT CAST(SCOPE_IDENTITY() AS int);",
            new { Name = $"{RunKey}-{suffix}", Slug = $"{RunKey}-{suffix}", OwnerUserId = ownerUserId });
        _accountIds.Add(accountId);
        await connection.ExecuteAsync("""
            INSERT INTO dbo.AccountUsers (AccountId, UserId, Role)
            VALUES (@AccountId, @UserId, 'owner');
            """, new { AccountId = accountId, UserId = ownerUserId });
        return accountId;
    }

    private async Task<int> InsertProductAsync(SqlConnection connection, int accountId, int ownerUserId, string suffix)
    {
        var productId = await connection.ExecuteScalarAsync<int>(@"
            INSERT INTO dbo.Products (Name, Description, Owner_User_ID, Manager_User_ID, Status, AccountId)
            VALUES (@Name, 'mobile integration product', @OwnerUserId, @OwnerUserId, 1, @AccountId);
            SELECT CAST(SCOPE_IDENTITY() AS int);",
            new { Name = $"{RunKey}-{suffix}", OwnerUserId = ownerUserId, AccountId = accountId });
        _productIds.Add(productId);
        return productId;
    }

    private static Task InsertProductUserAsync(SqlConnection connection, int productId, int userId, int roleId, string role)
    {
        return connection.ExecuteAsync(@"
            INSERT INTO dbo.Product_Users (Product_ID, User_ID, IS_DELETED, RoleId, [Status], [Role])
            VALUES (@ProductId, @UserId, 0, @RoleId, 1, @Role);",
            new { ProductId = productId, UserId = userId, RoleId = roleId, Role = role });
    }

    private async Task<int> InsertColumnAsync(SqlConnection connection, int productId, string name, string label, int order, string status)
    {
        var columnId = await connection.ExecuteScalarAsync<int>(@"
            INSERT INTO dbo.ProductColumns (ProductId, ColumnName, ColumnLabel, ColumnOrder, Icon, Color, Status, IsDefault,
                CreatedAt, IsDeleted)
            VALUES (@ProductId, @Name, @Label, @Order, '', 'blue', @Status, 1, GETDATE(), 0);
            SELECT CAST(SCOPE_IDENTITY() AS int);",
            new { ProductId = productId, Name = name, Label = label, Order = order, Status = status });
        _columnIds.Add(columnId);
        return columnId;
    }

    private async Task<int> InsertTaskAsync(
        SqlConnection connection,
        int productId,
        int columnId,
        int principalId,
        int userId,
        string suffix)
    {
        var taskId = await connection.ExecuteScalarAsync<int>(@"
            INSERT INTO dbo.Tasks
                (ProductId, Title, Description, ProductColumnId, Priority, Assignee, AssigneeId, AssigneePrincipalId, Tags,
                    CreatedAt, UpdatedAt, CreatedBy, UpdatedBy, IsDeleted)
            VALUES
                (@ProductId, @Title, 'seed task', @ColumnId, 'medium', 'Mobile User A', @UserId, @PrincipalId, '[]', GETDATE(),
                    GETDATE(), @UserId, @UserId, 0);
            SELECT CAST(SCOPE_IDENTITY() AS int);",
            new { ProductId = productId, Title = $"{RunKey}-{suffix}", ColumnId = columnId, PrincipalId = principalId, UserId = userId });
        _taskIds.Add(taskId);
        return taskId;
    }

    private static Task InsertTaskCommentAsync(SqlConnection connection, int taskId, int principalId, string text)
    {
        return connection.ExecuteAsync("""
            INSERT INTO dbo.TaskComments (TaskId, Author, Principal_ID, Text, CreatedAt)
            VALUES (@TaskId, 'seed', @PrincipalId, @Text, GETDATE());
            """, new { TaskId = taskId, PrincipalId = principalId, Text = text });
    }

    private static Task InsertSubTaskAsync(SqlConnection connection, int taskId, int userId, string title)
    {
        return connection.ExecuteAsync("""
            INSERT INTO dbo.TaskSubTasks (TaskId, Title, IsCompleted, Assignee, AssigneeId, CreatedAt, CreatedBy)
            VALUES (@TaskId, @Title, 0, '', NULL, GETDATE(), @UserId);
            """, new { TaskId = taskId, Title = title, UserId = userId });
    }

    private static Task InsertTaskHistoryAsync(SqlConnection connection, int taskId, int userId, string action)
    {
        return connection.ExecuteAsync("""
            INSERT INTO dbo.Task_History (Task_ID, Action_Type, Actor_User_ID, Actor_Name, Actor_Department, Notes, Created_At)
            VALUES (@TaskId, @Action, @UserId, 'seed', '', 'seed', GETDATE());
            """, new { TaskId = taskId, Action = action, UserId = userId });
    }

    private static string HashRefreshToken(string token)
    {
        using var sha256 = SHA256.Create();
        var bytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(token));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public async ValueTask DisposeAsync()
    {
        await using var connection = await _fixture.OpenConnectionAsync();
        // Include tasks created by real endpoints, not only the initial seed IDs.
        var ownedTasks = (await connection.QueryAsync<int>(
            "SELECT Id FROM dbo.Tasks WHERE ProductId IN @Ids",
            new { Ids = _productIds })).ToList();
        _taskIds.Clear();
        _taskIds.AddRange(ownedTasks);
        if (_taskIds.Count > 0)
        {
            await connection.ExecuteAsync("DELETE FROM dbo.TaskAttachments WHERE TaskId IN @Ids", new { Ids = _taskIds });
            await connection.ExecuteAsync("DELETE FROM dbo.TaskNotes WHERE TaskId IN @Ids", new { Ids = _taskIds });
            await connection.ExecuteAsync("DELETE FROM dbo.TaskSprintAssignments WHERE TaskId IN @Ids", new { Ids = _taskIds });
            await connection.ExecuteAsync("DELETE FROM dbo.TimeEntries WHERE TaskId IN @Ids", new { Ids = _taskIds });
        }
        if (_taskIds.Count > 0)
        {
            await connection.ExecuteAsync("DELETE FROM dbo.TaskSubTasks WHERE TaskId IN @Ids", new { Ids = _taskIds });
            await connection.ExecuteAsync("DELETE FROM dbo.TaskComments WHERE TaskId IN @Ids", new { Ids = _taskIds });
            await connection.ExecuteAsync("DELETE FROM dbo.Task_History WHERE Task_ID IN @Ids", new { Ids = _taskIds });
            await connection.ExecuteAsync("DELETE FROM dbo.Tasks WHERE Id IN @Ids", new { Ids = _taskIds });
        }

        await connection.ExecuteAsync("DELETE FROM dbo.ProductColumns WHERE Id IN @Ids", new { Ids = _columnIds });
        await connection.ExecuteAsync("DELETE FROM dbo.Product_Users WHERE Product_ID IN @Ids", new { Ids = _productIds });
        await connection.ExecuteAsync("DELETE FROM dbo.Product_User_Permissions WHERE Product_ID IN @Ids", new { Ids = _productIds });
        await connection.ExecuteAsync("DELETE FROM dbo.Products WHERE ID IN @Ids", new { Ids = _productIds });
        await connection.ExecuteAsync("DELETE FROM dbo.AccountUsers WHERE AccountId IN @Ids", new { Ids = _accountIds });
        await connection.ExecuteAsync("DELETE FROM dbo.Accounts WHERE Id IN @Ids", new { Ids = _accountIds });
        await connection.ExecuteAsync("DELETE FROM dbo.User_Principals WHERE ID IN @Ids", new { Ids = _userPrincipalIds });
        await connection.ExecuteAsync("DELETE FROM dbo.Principals WHERE ID IN @Ids", new { Ids = _principalIds });
        await connection.ExecuteAsync("DELETE FROM dbo.RefreshTokens WHERE UserId IN @Ids", new { Ids = _userIds });
        await connection.ExecuteAsync("DELETE FROM dbo.Login_OTP_Tokens WHERE User_ID IN @Ids", new { Ids = _userIds });
        await connection.ExecuteAsync("DELETE FROM dbo.User_Profiles WHERE User_ID IN @Ids", new { Ids = _userIds });
        await connection.ExecuteAsync("DELETE FROM dbo.Users WHERE ID IN @Ids", new { Ids = _userIds });
    }
}
