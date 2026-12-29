using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Infrastructure.Chat;
using TaskRite.Api.Infrastructure.UserProfiles;
using Xunit;

namespace TaskRite.Api.Tests;

/// <summary>The status codes, bodies and headers chat clients depend on.</summary>
public sealed class ChatResponseContractTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly Claim[] UserSeven = [new(ClaimTypes.NameIdentifier, "7"), new(ClaimTypes.Name, "seven")];
    private static readonly ChatCaller Caller = new(7, "seven");
    private static readonly DateTime Time = new(2026, 11, 1, 9, 30, 0);

    [Theory]
    [InlineData(ChatErrorKind.Invalid, typeof(BadRequestResult))]
    [InlineData(ChatErrorKind.Unauthorized, typeof(UnauthorizedResult))]
    [InlineData(ChatErrorKind.Forbidden, typeof(ForbidResult))]
    [InlineData(ChatErrorKind.NotFound, typeof(NotFoundResult))]
    public async Task An_error_without_a_message_leaves_the_body_to_the_framework(ChatErrorKind kind, Type expected)
        => Assert.IsType(expected, await RespondAsync(new ChatError(kind)));

    [Theory]
    [InlineData(ChatErrorKind.Invalid, 400)]
    [InlineData(ChatErrorKind.Forbidden, 403)]
    [InlineData(ChatErrorKind.NotFound, 404)]
    [InlineData(ChatErrorKind.Conflict, 409)]
    [InlineData(ChatErrorKind.Gone, 410)]
    [InlineData(ChatErrorKind.Unexpected, 500)]
    [InlineData(ChatErrorKind.Unavailable, 503)]
    public async Task An_error_with_a_message_becomes_a_plain_error_body(ChatErrorKind kind, int status)
    {
        var result = Assert.IsAssignableFrom<ObjectResult>(await RespondAsync(new ChatError(kind, "why")));
        Assert.Equal(status, result.StatusCode);
        Assert.Equal("""{"error":"why"}""", JsonSerializer.Serialize(result.Value, Web));
    }

    [Theory]
    [InlineData(null, null, null, null)]
    [InlineData("legacy", null, "legacy", null)]
    [InlineData("durable-v1", false, "durable-v1", "false")]
    [InlineData("durable-v1", true, "durable-v1", "true")]
    public async Task Send_message_reports_how_the_message_was_handled(
        string? durability, bool? replayed, string? durabilityHeader, string? replayedHeader)
    {
        var sender = RemediationProxy.Stub<IChatMessageSender>((_, args) =>
        {
            Assert.Equal(Caller, args[0]);
            return Task.FromResult(new ChatSendOutcome(ChatError.Forbidden, durability, replayed));
        });
        var controller = ChatControllerTestHost.Create(UserSeven, messageSender: sender);

        Assert.IsType<ForbidResult>(await controller.SendMessage(new SendMessageDto()));

        Assert.Equal(durabilityHeader, (string?)controller.Response.Headers["Chat-Message-Durability"]);
        Assert.Equal(replayedHeader, (string?)controller.Response.Headers["Chat-Message-Replayed"]);
    }

    [Fact]
    public async Task A_group_that_could_not_be_created_keeps_its_own_error_shape()
    {
        var groups = RemediationProxy.Stub<IChatGroupService>((_, _) =>
            Task.FromResult<ChatResult<CreateGroupResponseDto>>(ChatError.Unexpected("Could not create the group")));

        var result = Assert.IsType<ObjectResult>(
            await ChatControllerTestHost.Create(UserSeven, groups: groups).CreateGroup(new CreateGroupDto()));

        Assert.Equal(500, result.StatusCode);
        using var body = JsonDocument.Parse(JsonSerializer.Serialize(result.Value, Web));
        Assert.Equal(["message", "error"], body.RootElement.EnumerateObject().Select(property => property.Name));
        Assert.Equal("Could not create the group", body.RootElement.GetProperty("message").GetString());
        Assert.Equal("", body.RootElement.GetProperty("error").GetString());
    }

    public static TheoryData<object, string> Responses => new()
    {
        { new ConversationReadResponse(3, 2), """{"groupId":3,"insertedRows":2}""" },
        { new ConversationPinResponse(true, true, 4), """{"success":true,"isPinned":true,"sortOrder":4}""" },
        { new ConversationPinResponse(true, false), """{"success":true,"isPinned":false}""" },
        { new ConversationMuteChange(3, true), """{"conversationId":3,"isMuted":true}""" },
        { new GroupDescriptionResponse(3, null), """{"id":3,"description":null}""" },
        { new GroupDeletedResponse(3, true), """{"id":3,"deleted":true}""" },
        { new GroupMemberUnchangedResponse(3), """{"id":3,"changed":false}""" },
        { new GroupNameUnchangedResponse(3, "n"), """{"id":3,"name":"n","changed":false}""" },
        { new GroupPhotoUnchangedResponse(3, null), """{"id":3,"photoUrl":null,"changed":false}""" },
        { new GroupChangedResponse(3, "n", "p"), """{"id":3,"name":"n","photoUrl":"p","changed":true}""" },
        { new ChatMessagePage([], false, null, null, 50), """{"items":[],"hasMore":false,"oldestMessageId":null,"newestMessageId":null,"pageSize":50}""" },
        { new ChatMessageChange("9", 3, "", null, Time), """{"id":"9","groupId":3,"message":"","editedAt":null,"deletedAt":"2026-11-01T09:30:00"}""" },
        { new MessagePinChange(3, "9", true, 7), """{"groupId":3,"messageId":"9","pinned":true,"byUserId":7}""" },
        {
            new PinnedMessageResponse("9", 3, "m", 7, "u", null, null, Time, 8, "p", Time),
            """{"messageId":"9","groupId":3,"message":"m","userId":7,"username":"u","name":null,"surname":null,"sentAt":"2026-11-01T09:30:00","pinnedBy":8,"pinnedByName":"p","pinnedAt":"2026-11-01T09:30:00"}"""
        },
        {
            new MessageReactionGroup("+", 1, [new MessageReactionUser("u", 7, Time)]),
            """{"emoji":"\u002B","count":1,"users":[{"username":"u","userId":7,"createdAt":"2026-11-01T09:30:00"}]}"""
        },
        {
            new ChatPollResponse(1, 3, "q", "u", 7, Time, null, [new ChatPollOptionResponse(5, 5, "a", "a", 1, 2, true)], 2),
            """{"id":1,"groupId":3,"question":"q","createdBy":"u","createdByUserId":7,"createdAt":"2026-11-01T09:30:00","expiresAt":null,"options":[{"id":5,"optionId":5,"text":"a","optionText":"a","displayOrder":1,"voteCount":2,"hasUserVoted":true}],"totalVotes":2}"""
        },
        { new ChatPollSummary(1, "q", "u", Time, 2), """{"id":1,"question":"q","createdBy":"u","createdAt":"2026-11-01T09:30:00","totalVotes":2}""" },
        { ChatSearchResponse.Empty, """{"total":0,"counts":{"messages":0,"files":0,"tasks":0},"results":[]}""" },
        {
            new ChatSearchResult("9", 3, "g", true, 7, "u", null, null, null, "m", Time, null, "file"),
            """{"id":"9","groupId":3,"groupName":"g","isGroup":true,"userId":7,"username":"u","name":null,"surname":null,"avatarUrl":null,"message":"m","sentAt":"2026-11-01T09:30:00","replyToMessageId":null,"kind":"file"}"""
        },
    };

    [Theory]
    [MemberData(nameof(Responses), DisableDiscoveryEnumeration = true)]
    public void Response_fields_keep_their_names_and_order(object response, string expected)
        => Assert.Equal(expected, JsonSerializer.Serialize(response, Web));

    [Fact]
    public async Task Send_message_checks_the_request_in_a_fixed_order()
    {
        var mayAccess = false;
        var access = RemediationProxy.Stub<IWorkItemAccessService>((_, _) => Task.FromResult(mayAccess));
        var sender = new ChatMessageSender(
            Configuration(), null!, null!, null!, access, null!, NullLogger<ChatMessageSender>.Instance);
        async Task<ChatSendOutcome> Send(ChatCaller caller, string message, int? idempotencyVersion = null)
            => await sender.SendAsync(caller, new SendMessageDto { GroupId = 3, Message = message, IdempotencyVersion = idempotencyVersion }, default);

        var anonymous = new ChatCaller(0, null);
        AssertRefused(ChatErrorKind.Invalid, "Invalid data.", await Send(anonymous, " "));
        AssertRefused(ChatErrorKind.Invalid, "A message can be at most 500 characters.", await Send(anonymous, new string('x', 501)));
        AssertRefused(ChatErrorKind.Unauthorized, null, await Send(anonymous, "hi"));
        AssertRefused(ChatErrorKind.Forbidden, null, await Send(new ChatCaller(7, null), "hi"));
        mayAccess = true;
        AssertRefused(ChatErrorKind.Unauthorized, null, await Send(new ChatCaller(7, null), "hi"));
        AssertRefused(ChatErrorKind.Invalid, "Group activity messages are generated by the server.", await Send(Caller, """{"type":"group_activity"}"""));
        AssertRefused(ChatErrorKind.Invalid, "chat_version_invalid", await Send(Caller, "hi", idempotencyVersion: 2));
        AssertRefused(ChatErrorKind.Unavailable, "chat_durable_disabled", await Send(Caller, "hi", idempotencyVersion: 1));
    }

    [Theory]
    [InlineData(403, ChatErrorKind.Forbidden, null)]
    [InlineData(400, ChatErrorKind.Invalid, "code")]
    public async Task A_refused_legacy_insert_still_names_the_legacy_path(int status, ChatErrorKind kind, string? message)
    {
        var access = RemediationProxy.Stub<IWorkItemAccessService>((_, _) => Task.FromResult(true));
        var mutations = RemediationProxy.Stub<IChatMutationRepository>((_, _) =>
            Task.FromException<int>(new DurableChatException(status, "code")));
        var sender = new ChatMessageSender(
            Configuration(), null!, null!, null!, access, mutations, NullLogger<ChatMessageSender>.Instance);

        var outcome = await sender.SendAsync(Caller, new SendMessageDto { GroupId = 3, Message = "hi" }, default);

        Assert.Equal(new ChatError(kind, message), outcome.Result.Error);
        Assert.Equal("legacy", outcome.Durability);
        Assert.Null(outcome.Replayed);
    }

    [Theory]
    [InlineData(" Ada ", "Lovelace", "ada", "Ada Lovelace")]
    [InlineData("", " Lovelace ", "ada", "Lovelace")]
    [InlineData(" ", "", " ada ", "ada")]
    [InlineData("", "", "", "User")]
    public void Display_name_falls_back_to_the_username(string name, string surname, string username, string expected)
        => Assert.Equal(expected, UserDisplayInfoProvider.BuildDisplayName(name, surname, username));

    private static Task<IActionResult> RespondAsync(ChatError error)
        => ChatControllerTestHost.Create(UserSeven, messageSender: RemediationProxy.Stub<IChatMessageSender>(
            (_, _) => Task.FromResult(new ChatSendOutcome(error)))).SendMessage(new SendMessageDto());

    private static void AssertRefused(ChatErrorKind kind, string? message, ChatSendOutcome outcome)
    {
        Assert.Equal(new ChatError(kind, message), outcome.Result.Error);
        Assert.Null(outcome.Durability);
    }

    private static IConfiguration Configuration() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = "never-opened-synthetic" }).Build();
}
