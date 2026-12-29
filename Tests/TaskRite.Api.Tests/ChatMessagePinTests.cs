using System.Reflection;
using Microsoft.AspNetCore.Mvc.Routing;
using TaskRite.Api.Controllers;
using TaskRite.Api.Infrastructure.Chat;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class ChatMessagePinTests
{
    private static string Migration()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "database", "migrations", "0074_chat_message_pins_and_mutes.sql");
            if (File.Exists(path))
                return File.ReadAllText(path);
        }
        Assert.Fail("0074_chat_message_pins_and_mutes.sql not found");
        return "";
    }

    [Fact]
    public void A_message_is_pinned_at_most_once_and_listed_per_conversation()
    {
        var sql = Migration();
        Assert.Contains("MessageId int NOT NULL CONSTRAINT PK_ChatMessagePins PRIMARY KEY", sql);
        Assert.Contains("CREATE INDEX IX_ChatMessagePins_GroupId ON dbo.ChatMessagePins (GroupId, PinnedAt DESC)", sql);
        Assert.Contains("IF OBJECT_ID(N'dbo.ChatMessagePins', N'U') IS NULL", sql);
    }

    [Fact]
    public void Muting_is_per_person_and_per_conversation()
    {
        var sql = Migration();
        Assert.Contains("CONSTRAINT PK_ChatConversationMutes PRIMARY KEY (UserId, ConversationId)", sql);
        Assert.Contains("IF OBJECT_ID(N'dbo.ChatConversationMutes', N'U') IS NULL", sql);
    }

    [Theory]
    [InlineData(nameof(ChatController.GetPinnedMessages), "GET", "conversations/{groupId:int}/pinned-messages")]
    [InlineData(nameof(ChatController.PinMessage), "POST", "messages/{messageId:int}/pin")]
    [InlineData(nameof(ChatController.UnpinMessage), "DELETE", "messages/{messageId:int}/pin")]
    [InlineData(nameof(ChatController.MuteConversation), "POST", "conversations/{conversationId:int}/mute")]
    [InlineData(nameof(ChatController.UnmuteConversation), "DELETE", "conversations/{conversationId:int}/mute")]
    public void Pin_and_mute_routes_use_the_expected_verbs(string action, string verb, string template)
    {
        var method = typeof(ChatController).GetMethod(action)!;
        var route = method.GetCustomAttributes<HttpMethodAttribute>().Single();
        Assert.Contains(verb, route.HttpMethods);
        Assert.Equal(template, route.Template);
    }

    [Fact]
    public void The_pinned_bar_has_a_bounded_size()
        => Assert.InRange(ChatMessagePinService.MaxPinnedMessages, 10, 100);
}
