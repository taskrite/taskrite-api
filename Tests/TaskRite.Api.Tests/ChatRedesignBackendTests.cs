using System.Reflection;
using Microsoft.AspNetCore.Mvc.Routing;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Controllers;
using TaskRite.Api.Infrastructure.Chat;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class ChatRedesignBackendTests
{
    private static string Migration()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "database", "migrations", "0075_chat_group_description_and_thread_replies.sql");
            if (File.Exists(path))
                return File.ReadAllText(path);
        }
        Assert.Fail("0075_chat_group_description_and_thread_replies.sql not found");
        return "";
    }

    [Fact]
    public void The_migration_adds_both_columns_only_when_missing()
    {
        var sql = Migration();
        Assert.Contains("IF COL_LENGTH(N'dbo.ChatGroups', N'Description') IS NULL", sql);
        Assert.Contains("ALTER TABLE dbo.ChatGroups ADD Description nvarchar(500) NULL", sql);
        Assert.Contains("IF COL_LENGTH(N'dbo.ChatMessages', N'ThreadOnly') IS NULL", sql);
        Assert.Contains("ThreadOnly bit NOT NULL CONSTRAINT DF_ChatMessages_ThreadOnly DEFAULT (0)", sql);
    }

    [Fact]
    public void The_description_limit_matches_the_column()
    {
        Assert.Equal(500, ChatGroupService.MaxGroupDescriptionLength);
        Assert.Contains($"nvarchar({ChatGroupService.MaxGroupDescriptionLength})", Migration());
    }

    [Theory]
    [InlineData(nameof(ChatController.SearchMessages), "GET", "search")]
    [InlineData(nameof(ChatController.UpdateGroupDescription), "POST", "conversations/{groupId:int}/description")]
    [InlineData(nameof(ChatController.DeleteGroup), "DELETE", "conversations/{groupId:int}")]
    public void New_routes_use_the_expected_verbs(string action, string verb, string template)
    {
        var method = typeof(ChatController).GetMethod(action)!;
        var route = method.GetCustomAttributes<HttpMethodAttribute>().Single();
        Assert.Contains(verb, route.HttpMethods);
        Assert.Equal(template, route.Template);
    }

    [Fact]
    public void Search_is_bounded()
    {
        Assert.InRange(ChatMessageSearchService.MaxSearchResults, 20, 500);
        Assert.InRange(ChatMessageSearchService.MaxSearchQueryLength, 50, 1000);
    }

    [Theory]
    [InlineData("50%_off", @"50\%\_off")]
    [InlineData(@"[a]\b", @"\[a]\\b")]
    [InlineData("plain", "plain")]
    public void Search_text_is_matched_literally(string input, string expected)
    {
        var escape = typeof(ChatMessageSearchService).GetMethod("EscapeLike", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.Equal(expected, escape.Invoke(null, [input]));
    }

    [Fact]
    public void Search_filters_bind_from_the_query_string()
    {
        var names = typeof(ChatMessageSearchQuery).GetProperties().Select(p => p.Name).ToHashSet();
        foreach (var name in new[] { "Q", "GroupId", "ProductId", "From", "Since", "Until", "MentionsMe", "HasFile", "HasTask", "Kind", "Sort" })
            Assert.Contains(name, names);
    }
}
