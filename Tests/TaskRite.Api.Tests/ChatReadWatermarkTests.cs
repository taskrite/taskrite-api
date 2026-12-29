using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.SqlClient;
using TaskRite.Api.Hubs;
using TaskRite.Api.Infrastructure.Chat;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class ChatReadWatermarkTests
{
    private static string Migration()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "database", "migrations", "0077_chat_read_watermark.sql");
            if (File.Exists(path))
                return File.ReadAllText(path);
        }
        Assert.Fail("0077_chat_read_watermark.sql not found");
        return "";
    }

    [Fact]
    public void The_migration_is_additive_and_idempotent()
    {
        var sql = Migration();
        Assert.Contains("IF COL_LENGTH(N'dbo.ChatGroupMembers', N'LastReadMessageId') IS NULL", sql);
        Assert.Contains("ALTER TABLE dbo.ChatGroupMembers ADD LastReadMessageId int NULL", sql);
        Assert.Contains("CREATE INDEX IX_ChatMessages_Group_Id ON dbo.ChatMessages (GroupId, Id) INCLUDE (UserId)", sql);
        Assert.Contains("CREATE INDEX IX_ChatMessageReads_Message_User ON dbo.ChatMessageReads (ChatMessageId, UserId)", sql);
        Assert.Equal(2, CountOf(sql, "IF NOT EXISTS"));
        foreach (var forbidden in new[] { "DROP ", "DELETE ", "TRUNCATE ", "UPDATE ", "BEGIN TRAN" })
            Assert.DoesNotContain(forbidden, sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_unread_count_skips_messages_at_or_below_the_watermark()
    {
        using var connection = new SqlConnection();
        using var command = ChatQueryRepository.CreateConversationListCommand(connection, pinnedOnly: false);
        Assert.Contains("AND m.Id > ISNULL(gm.LastReadMessageId, 0)", command.CommandText);
        // The per-message read check stays, so the count is exact above the watermark.
        Assert.Contains("FROM dbo.ChatMessageReads r", command.CommandText);
    }

    [Fact]
    public void Mark_read_moves_the_watermark_forward_only_and_never_past_an_unread_message()
    {
        Assert.Contains("AND m.Id > ISNULL((SELECT MAX(LastReadMessageId)", ChatQueryRepository.MarkReadSql);
        Assert.Contains("SELECT MIN(m.Id) - 1", ChatQueryRepository.ReadWatermarkSql);
        Assert.Contains("AND m.Id > ISNULL((SELECT MAX(LastReadMessageId)", ChatQueryRepository.ReadWatermarkSql);
        var move = ChatQueryRepository.MoveWatermarkSql;
        Assert.Contains("AND @Watermark > ISNULL(LastReadMessageId, 0)", move);
        Assert.Contains("WHERE GroupId = @GroupId\n              AND UserId = @UserId", move.Replace("\r\n", "\n"));
    }

    [Fact]
    public void JoinGroups_is_bounded_and_returns_the_joined_ids()
    {
        Assert.Equal(200, GeneralHub.MaxJoinGroupsBatch);
        var method = typeof(GeneralHub).GetMethod(nameof(GeneralHub.JoinGroups), BindingFlags.Public | BindingFlags.Instance)!;
        Assert.Equal(typeof(Task<int[]>), method.ReturnType);
        Assert.Equal(typeof(int[]), method.GetParameters().Single().ParameterType);
    }

    [Fact]
    public async Task JoinGroups_refuses_an_oversized_batch_before_touching_anything()
    {
        var hub = (GeneralHub)RuntimeHelpers.GetUninitializedObject(typeof(GeneralHub));
        await Assert.ThrowsAsync<HubException>(() => hub.JoinGroups(Enumerable.Range(1, GeneralHub.MaxJoinGroupsBatch + 1).ToArray()));
        Assert.Empty(await hub.JoinGroups([]));
        Assert.Empty(await hub.JoinGroups(null!));
    }

    private static int CountOf(string text, string value)
    {
        var count = 0;
        for (var index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
            count++;
        return count;
    }
}
