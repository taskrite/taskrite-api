using Dapper;
using Microsoft.Data.SqlClient;

namespace TaskRite.Api.IntegrationTests;

public sealed class TenantIsolationSqlFixture : IAsyncDisposable
{
    private readonly SqlServerIntegrationFixture _fixture;
    private readonly List<int> _messageIds = new();
    private readonly List<int> _groupIds = new();
    private readonly List<int> _productIds = new();
    private readonly List<int> _accountIds = new();
    private readonly List<int> _userIds = new();
    private readonly List<int> _pollIds = new();

    private TenantIsolationSqlFixture(SqlServerIntegrationFixture fixture, string runKey)
    {
        _fixture = fixture;
        RunKey = runKey;
    }

    public string RunKey { get; }
    public string ManagerAUsername => $"{RunKey}_manager_a";
    public string MemberAUsername => $"{RunKey}_member_a";
    public string ViewerAUsername => $"{RunKey}_viewer_a";
    public string OutsiderBUsername => $"{RunKey}_outsider_b";
    public int ManagerAUserId { get; private set; }
    public int MemberAUserId { get; private set; }
    public int ViewerAUserId { get; private set; }
    public int OutsiderBUserId { get; private set; }
    public int ProductAId { get; private set; }
    public int ProductBId { get; private set; }
    public int GroupAId { get; private set; }
    public int GroupBId { get; private set; }
    public int MessageAId { get; private set; }
    public int MessageBId { get; private set; }

    public static async Task<TenantIsolationSqlFixture> CreateAsync(SqlServerIntegrationFixture fixture)
    {
        await fixture.AssertSafeSchemaAsync();
        var runKey = "it_" + Guid.NewGuid().ToString("N")[..12];
        var scope = new TenantIsolationSqlFixture(fixture, runKey);
        await scope.SeedAsync();
        return scope;
    }

    private async Task SeedAsync()
    {
        await using var connection = await _fixture.OpenConnectionAsync();
        await EnsureProductRolesAsync(connection);

        ManagerAUserId = await InsertUserAsync(connection, "manager_a");
        MemberAUserId = await InsertUserAsync(connection, "member_a");
        ViewerAUserId = await InsertUserAsync(connection, "viewer_a");
        OutsiderBUserId = await InsertUserAsync(connection, "outsider_b");

        var accountAId = await InsertAccountAsync(connection, ManagerAUserId, "account-a");
        var accountBId = await InsertAccountAsync(connection, OutsiderBUserId, "account-b");

        ProductAId = await InsertProductAsync(connection, accountAId, ManagerAUserId, "product-a");
        ProductBId = await InsertProductAsync(connection, accountBId, OutsiderBUserId, "product-b");

        await InsertProductUserAsync(connection, ProductAId, ManagerAUserId, 1);
        await InsertProductUserAsync(connection, ProductAId, MemberAUserId, 5);
        await InsertProductUserAsync(connection, ProductAId, ViewerAUserId, 5);
        await InsertProductUserAsync(connection, ProductBId, OutsiderBUserId, 1);

        GroupAId = await InsertGroupAsync(connection, ProductAId, ManagerAUserId, "group-a");
        GroupBId = await InsertGroupAsync(connection, ProductBId, OutsiderBUserId, "group-b");

        await InsertGroupMemberAsync(connection, GroupAId, ManagerAUserId, true);
        await InsertGroupMemberAsync(connection, GroupAId, MemberAUserId, false);
        await InsertGroupMemberAsync(connection, GroupBId, OutsiderBUserId, true);

        MessageAId = await InsertMessageAsync(connection, GroupAId, MemberAUserId, "hello-a");
        MessageBId = await InsertMessageAsync(connection, GroupBId, OutsiderBUserId, "hello-b");
    }

    private static Task EnsureProductRolesAsync(SqlConnection connection)
    {
        return connection.ExecuteAsync(@"
            MERGE dbo.ProductRoles AS target
            USING (VALUES
                (1, 'cto', 'CTO', 'Can manage product members.', 1, 1, 1, 10),
                (5, 'software_developer', 'Software Developer', 'Regular product member.', 0, 0, 0, 50)
            ) AS source (Id, [Key], [Name], [Description], CanManageMembers, CanAccessDeliveryControl, CanAccessBilling, SortOrder)
            ON target.Id = source.Id
            WHEN MATCHED THEN
                UPDATE SET [Key] = source.[Key],
                           [Name] = source.[Name],
                           [Description] = source.[Description],
                           CanManageMembers = source.CanManageMembers,
                           CanAccessDeliveryControl = source.CanAccessDeliveryControl,
                           CanAccessBilling = source.CanAccessBilling,
                           SortOrder = source.SortOrder,
                           IsActive = 1
            WHEN NOT MATCHED THEN
                INSERT (Id, [Key], [Name], [Description], CanManageMembers, CanAccessDeliveryControl, CanAccessBilling, SortOrder, IsActive)
                VALUES (source.Id, source.[Key], source.[Name], source.[Description], source.CanManageMembers, source.CanAccessDeliveryControl, source.CanAccessBilling, source.SortOrder, 1);");
    }

    private async Task<int> InsertUserAsync(SqlConnection connection, string suffix)
    {
        var username = $"{RunKey}_{suffix}";
        var userId = await connection.ExecuteScalarAsync<int>(@"
            INSERT INTO dbo.Users
                (Username, Password, Mail, Role_ID, Is_Active, Is_Delete, Insert_Datetime, Name, Surname, IsEmailVerified)
            VALUES
                (@Username, 'integration-test-password', @Mail, 1, 1, 0, SYSDATETIME(), @Name, 'Integration', 1);
            SELECT CAST(SCOPE_IDENTITY() AS int);",
            new { Username = username, Mail = $"{username}@example.test", Name = suffix });

        _userIds.Add(userId);
        await connection.ExecuteAsync(@"
            INSERT INTO dbo.User_Profiles (User_ID, Name, Surname, Mail)
            VALUES (@UserId, @Name, 'Integration', @Mail);",
            new { UserId = userId, Name = suffix, Mail = $"{username}@example.test" });

        return userId;
    }

    private async Task<int> InsertAccountAsync(SqlConnection connection, int ownerUserId, string suffix)
    {
        var accountId = await connection.ExecuteScalarAsync<int>(@"
            INSERT INTO dbo.Accounts (Name, Slug, OwnerUserId, DeploymentType, Status)
            VALUES (@Name, @Slug, @OwnerUserId, 'SaaS', 'active');
            SELECT CAST(SCOPE_IDENTITY() AS int);",
            new { Name = $"{RunKey}-{suffix}", Slug = $"{RunKey}-{suffix}", OwnerUserId = ownerUserId });

        _accountIds.Add(accountId);
        await connection.ExecuteAsync(@"
            INSERT INTO dbo.AccountUsers (AccountId, UserId, Role)
            VALUES (@AccountId, @UserId, 'owner');",
            new { AccountId = accountId, UserId = ownerUserId });

        return accountId;
    }

    private async Task<int> InsertProductAsync(SqlConnection connection, int accountId, int ownerUserId, string suffix)
    {
        var productId = await connection.ExecuteScalarAsync<int>(@"
            INSERT INTO dbo.Products (Name, Description, Owner_User_ID, Manager_User_ID, Status, AccountId)
            VALUES (@Name, 'integration test product', @OwnerUserId, @OwnerUserId, 1, @AccountId);
            SELECT CAST(SCOPE_IDENTITY() AS int);",
            new { Name = $"{RunKey}-{suffix}", OwnerUserId = ownerUserId, AccountId = accountId });

        _productIds.Add(productId);
        return productId;
    }

    private static Task InsertProductUserAsync(SqlConnection connection, int productId, int userId, int roleId)
    {
        return connection.ExecuteAsync(@"
            INSERT INTO dbo.Product_Users (Product_ID, User_ID, IS_DELETED, RoleId)
            VALUES (@ProductId, @UserId, 0, @RoleId);",
            new { ProductId = productId, UserId = userId, RoleId = roleId });
    }

    public async Task AddProductMembershipAsync(int productId, int userId, int roleId = 5)
    {
        await using var connection = await _fixture.OpenConnectionAsync();
        await InsertProductUserAsync(connection, productId, userId, roleId);
    }

    public async Task<int> AddAccessibleGroupAsync(int productId, int createdBy, int memberUserId, string suffix)
    {
        await using var connection = await _fixture.OpenConnectionAsync();
        var groupId = await InsertGroupAsync(connection, productId, createdBy, suffix);
        await InsertGroupMemberAsync(connection, groupId, createdBy, true);
        if (memberUserId != createdBy)
        {
            await InsertGroupMemberAsync(connection, groupId, memberUserId, false);
        }

        await InsertMessageAsync(connection, groupId, createdBy, $"{suffix}-message");
        return groupId;
    }

    public async Task AddPinAsync(int productId, int userId, int conversationId, int sortOrder, bool isDeleted = false)
    {
        await using var connection = await _fixture.OpenConnectionAsync();
        await connection.ExecuteAsync(@"
            INSERT INTO dbo.ChatConversationPins
                (ProductId, UserId, ConversationId, SortOrder, CreatedAt, UpdatedAt, CreatedBy, UpdatedBy, IsDeleted)
            VALUES
                (@ProductId, @UserId, @ConversationId, @SortOrder, GETDATE(), GETDATE(), @UserId, @UserId, @IsDeleted);",
            new { ProductId = productId, UserId = userId, ConversationId = conversationId, SortOrder = sortOrder, IsDeleted = isDeleted });
    }

    public async Task<int> CountMessagesAsync(int groupId, string message)
    {
        await using var connection = await _fixture.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<int>(@"
            SELECT COUNT(1)
            FROM dbo.ChatMessages
            WHERE GroupId = @GroupId AND Message = @Message",
            new { GroupId = groupId, Message = message });
    }

    public async Task<int> CountPinsAsync(int userId, int conversationId)
    {
        await using var connection = await _fixture.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<int>(@"
            SELECT COUNT(1)
            FROM dbo.ChatConversationPins
            WHERE UserId = @UserId AND ConversationId = @ConversationId",
            new { UserId = userId, ConversationId = conversationId });
    }

    public async Task<int?> GetActivePinSortOrderAsync(int productId, int userId, int conversationId)
    {
        await using var connection = await _fixture.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<int?>(@"
            SELECT SortOrder
            FROM dbo.ChatConversationPins
            WHERE ProductId = @ProductId
              AND UserId = @UserId
              AND ConversationId = @ConversationId
              AND IsDeleted = 0",
            new { ProductId = productId, UserId = userId, ConversationId = conversationId });
    }

    public async Task<int> CountGroupMembersAsync(int groupId, int userId)
    {
        await using var connection = await _fixture.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<int>(@"
            SELECT COUNT(1)
            FROM dbo.ChatGroupMembers
            WHERE GroupId = @GroupId AND UserId = @UserId",
            new { GroupId = groupId, UserId = userId });
    }

    public async Task<int> CountMessageReadsAsync(int messageId, int userId)
    {
        await using var connection = await _fixture.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<int>(@"
            SELECT COUNT(1)
            FROM dbo.ChatMessageReads
            WHERE ChatMessageId = @MessageId AND UserId = @UserId",
            new { MessageId = messageId, UserId = userId });
    }

    public async Task<int> CountReactionsAsync(int messageId, int userId, string emoji)
    {
        await using var connection = await _fixture.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<int>(@"
            SELECT COUNT(1)
            FROM dbo.ChatMessageReactions
            WHERE MessageId = @MessageId AND UserId = @UserId AND Emoji = @Emoji",
            new { MessageId = messageId, UserId = userId, Emoji = emoji });
    }

    public async Task<(int PollId, int OptionAId, int OptionBId)> AddPollAsync(int groupId, int createdBy, string suffix)
    {
        await using var connection = await _fixture.OpenConnectionAsync();
        var pollId = await connection.ExecuteScalarAsync<int>(@"
            INSERT INTO dbo.ChatPolls (GroupId, CreatedBy, Question, CreatedAt, ExpiresAt, IsActive)
            VALUES (@GroupId, @CreatedBy, @Question, GETDATE(), NULL, 1);
            SELECT CAST(SCOPE_IDENTITY() AS int);",
            new { GroupId = groupId, CreatedBy = createdBy, Question = $"{RunKey}-{suffix}" });

        _pollIds.Add(pollId);

        var optionAId = await AddPollOptionAsync(connection, pollId, $"{suffix}-option-a", 0);
        var optionBId = await AddPollOptionAsync(connection, pollId, $"{suffix}-option-b", 1);
        return (pollId, optionAId, optionBId);
    }

    public async Task AddPollVoteAsync(int pollId, int optionId, int userId)
    {
        await using var connection = await _fixture.OpenConnectionAsync();
        await connection.ExecuteAsync(@"
            INSERT INTO dbo.ChatPollVotes (PollId, OptionId, UserId, VotedAt)
            VALUES (@PollId, @OptionId, @UserId, GETDATE());",
            new { PollId = pollId, OptionId = optionId, UserId = userId });
    }

    public async Task<int> CountPollsAsync(int groupId, string question)
    {
        await using var connection = await _fixture.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<int>(@"
            SELECT COUNT(1)
            FROM dbo.ChatPolls
            WHERE GroupId = @GroupId AND Question = @Question",
            new { GroupId = groupId, Question = question });
    }

    public async Task<int> CountPollOptionsAsync(int pollId)
    {
        await using var connection = await _fixture.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<int>(@"
            SELECT COUNT(1)
            FROM dbo.ChatPollOptions
            WHERE PollId = @PollId",
            new { PollId = pollId });
    }

    public async Task<int> CountPollOptionsForQuestionAsync(int groupId, string question)
    {
        await using var connection = await _fixture.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<int>(@"
            SELECT COUNT(1)
            FROM dbo.ChatPollOptions po
            INNER JOIN dbo.ChatPolls p ON p.Id = po.PollId
            WHERE p.GroupId = @GroupId AND p.Question = @Question",
            new { GroupId = groupId, Question = question });
    }

    public async Task<int> CountPollVotesAsync(int pollId, int userId)
    {
        await using var connection = await _fixture.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<int>(@"
            SELECT COUNT(1)
            FROM dbo.ChatPollVotes
            WHERE PollId = @PollId AND UserId = @UserId",
            new { PollId = pollId, UserId = userId });
    }

    public async Task<int> CountPollVotesForOptionAsync(int pollId, int optionId)
    {
        await using var connection = await _fixture.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<int>(@"
            SELECT COUNT(1)
            FROM dbo.ChatPollVotes
            WHERE PollId = @PollId AND OptionId = @OptionId",
            new { PollId = pollId, OptionId = optionId });
    }

    private async Task<int> InsertGroupAsync(SqlConnection connection, int productId, int createdBy, string suffix)
    {
        var groupId = await connection.ExecuteScalarAsync<int>(@"
            INSERT INTO dbo.ChatGroups (Name, ProductId, CreatedBy, CreatedAt, IsActive, IsGroup)
            VALUES (@Name, @ProductId, @CreatedBy, GETDATE(), 1, 1);
            SELECT CAST(SCOPE_IDENTITY() AS int);",
            new { Name = $"{RunKey}-{suffix}", ProductId = productId, CreatedBy = createdBy });

        _groupIds.Add(groupId);
        return groupId;
    }

    private static Task InsertGroupMemberAsync(SqlConnection connection, int groupId, int userId, bool isAdmin)
    {
        return connection.ExecuteAsync(@"
            INSERT INTO dbo.ChatGroupMembers (GroupId, UserId, JoinedAt, IsAdmin)
            VALUES (@GroupId, @UserId, GETDATE(), @IsAdmin);",
            new { GroupId = groupId, UserId = userId, IsAdmin = isAdmin });
    }

    private async Task<int> InsertMessageAsync(SqlConnection connection, int groupId, int userId, string message)
    {
        var messageId = await connection.ExecuteScalarAsync<int>(@"
            INSERT INTO dbo.ChatMessages (GroupId, UserId, Message, SentAt)
            VALUES (@GroupId, @UserId, @Message, GETDATE());
            SELECT CAST(SCOPE_IDENTITY() AS int);",
            new { GroupId = groupId, UserId = userId, Message = $"{RunKey}-{message}" });

        _messageIds.Add(messageId);
        return messageId;
    }

    private async Task<int> AddPollOptionAsync(SqlConnection connection, int pollId, string suffix, int displayOrder)
    {
        var optionId = await connection.ExecuteScalarAsync<int>(@"
            INSERT INTO dbo.ChatPollOptions (PollId, OptionText, DisplayOrder)
            VALUES (@PollId, @OptionText, @DisplayOrder);
            SELECT CAST(SCOPE_IDENTITY() AS int);",
            new { PollId = pollId, OptionText = $"{RunKey}-{suffix}", DisplayOrder = displayOrder });

        return optionId;
    }

    public async ValueTask DisposeAsync()
    {
        await using var connection = await _fixture.OpenConnectionAsync();

        if (_pollIds.Count > 0)
        {
            await connection.ExecuteAsync("DELETE FROM dbo.ChatPollVotes WHERE PollId IN @Ids", new { Ids = _pollIds });
            await connection.ExecuteAsync("DELETE FROM dbo.ChatPollOptions WHERE PollId IN @Ids", new { Ids = _pollIds });
            await connection.ExecuteAsync("DELETE FROM dbo.ChatPolls WHERE Id IN @Ids", new { Ids = _pollIds });
        }

        await connection.ExecuteAsync(@"
            DELETE pv
            FROM dbo.ChatPollVotes pv
            INNER JOIN dbo.ChatPolls p ON p.Id = pv.PollId
            WHERE p.GroupId IN @Ids", new { Ids = _groupIds });
        await connection.ExecuteAsync(@"
            DELETE po
            FROM dbo.ChatPollOptions po
            INNER JOIN dbo.ChatPolls p ON p.Id = po.PollId
            WHERE p.GroupId IN @Ids", new { Ids = _groupIds });
        await connection.ExecuteAsync("DELETE FROM dbo.ChatPolls WHERE GroupId IN @Ids", new { Ids = _groupIds });

        _messageIds.AddRange(await connection.QueryAsync<int>(
            "SELECT Id FROM dbo.ChatMessages WHERE GroupId IN @Ids",
            new { Ids = _groupIds }));

        await connection.ExecuteAsync("DELETE FROM dbo.ChatMessageReactions WHERE MessageId IN @Ids", new { Ids = _messageIds });
        await connection.ExecuteAsync("DELETE FROM dbo.ChatMessageMentions WHERE MessageId IN @Ids", new { Ids = _messageIds });
        await connection.ExecuteAsync("DELETE FROM dbo.ChatMessageReads WHERE ChatMessageId IN @Ids", new { Ids = _messageIds });
        await connection.ExecuteAsync("DELETE FROM dbo.ChatMessages WHERE Id IN @Ids", new { Ids = _messageIds });
        await connection.ExecuteAsync("DELETE FROM dbo.ChatConversationPins WHERE ConversationId IN @Ids", new { Ids = _groupIds });
        await connection.ExecuteAsync("DELETE FROM dbo.ChatGroupMembers WHERE GroupId IN @Ids", new { Ids = _groupIds });
        await connection.ExecuteAsync("DELETE FROM dbo.ChatGroups WHERE Id IN @Ids", new { Ids = _groupIds });
        await connection.ExecuteAsync("DELETE FROM dbo.Product_User_Permissions WHERE Product_ID IN @Ids", new { Ids = _productIds });
        await connection.ExecuteAsync("DELETE FROM dbo.Product_Users WHERE Product_ID IN @Ids", new { Ids = _productIds });
        await connection.ExecuteAsync("""
            DELETE dbo.Department_Users
            WHERE Department_ID IN (SELECT ID FROM dbo.Departments WHERE Product_ID IN @Ids);
            DELETE dbo.Departments
            WHERE Product_ID IN @Ids
            """, new { Ids = _productIds });
        await connection.ExecuteAsync("DELETE FROM dbo.Products WHERE ID IN @Ids", new { Ids = _productIds });
        await connection.ExecuteAsync("DELETE FROM dbo.AccountUsers WHERE AccountId IN @Ids", new { Ids = _accountIds });
        await connection.ExecuteAsync("DELETE FROM dbo.Accounts WHERE Id IN @Ids", new { Ids = _accountIds });
        await connection.ExecuteAsync("DELETE FROM dbo.RefreshTokens WHERE UserId IN @Ids", new { Ids = _userIds });
        await connection.ExecuteAsync("DELETE FROM dbo.Principals WHERE User_ID IN @Ids", new { Ids = _userIds });
        await connection.ExecuteAsync("DELETE FROM dbo.User_Profiles WHERE User_ID IN @Ids", new { Ids = _userIds });
        await connection.ExecuteAsync("DELETE FROM dbo.Users WHERE ID IN @Ids", new { Ids = _userIds });
    }
}
