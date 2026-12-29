using Dapper;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Chat.Models;
using TaskRite.Api.Infrastructure.Calls;
using TaskRite.Api.Infrastructure.Chat;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.DatabaseTests;

[Collection(DatabaseCollection.Name)]
public sealed class ChatTests(TestDatabase test)
{
    private readonly ChatServices _chat = new(test.Configuration);

    [Fact]
    public async Task Conversation_list_shows_the_last_message_unread_count_members_and_preferences()
    {
        var scene = await ChatScene.CreateAsync(test, _chat);
        var first = await _chat.SendAsync(scene.Owner, scene.GroupId, "Merhaba @" + scene.Member.Username);
        await _chat.SendAsync(scene.Owner, scene.GroupId, "İkinci");
        await _chat.SendAsync(scene.Owner, scene.GroupId, "yalnız konu", first, threadOnly: true);
        (await _chat.Groups.UpdateDescriptionAsync(scene.Owner, scene.GroupId, new UpdateGroupDescriptionDto { Description = "Açıklama" }, default)).Ok();
        (await _chat.Preferences.MuteAsync(scene.Member, scene.GroupId, default)).Ok();
        (await _chat.Preferences.MuteAsync(scene.Member, scene.GroupId, default)).Ok();

        var row = await _chat.ConversationAsync(scene.Member, scene.Product.Id, scene.GroupId);
        Assert.Equal(("Takım", "İkinci", "Ada Lovelace", 3, 2), (row.name, row.lastMessage, row.lastMessageUsername, row.unreadCount, row.memberCount));
        Assert.Equal((true, true, "Açıklama"), (row.isGroup, row.isMuted, row.description));
        Assert.Equal(2, row.users.Count);
        Assert.Contains(_chat.Notifications.Messages, message => message.UserIds.Single() == scene.Member.UserId);

        (await _chat.Preferences.UnmuteAsync(scene.Member, scene.GroupId, default)).Ok();
        Assert.Equal(3, (await _chat.Conversations.MarkAsReadAsync(scene.Member, scene.GroupId)).Ok().InsertedRows);
        Assert.Equal(0, (await _chat.Conversations.MarkAsReadAsync(scene.Member, scene.GroupId)).Ok().InsertedRows);
        row = await _chat.ConversationAsync(scene.Member, scene.Product.Id, scene.GroupId);
        Assert.Equal((0, false), (row.unreadCount, row.isMuted));
        Assert.Equal(2, (await _chat.Conversations.GetMembersAsync(scene.Member, scene.GroupId, default)).Ok().Count);
        Assert.Contains((await _chat.Conversations.GetProductUsersAsync(scene.Owner, scene.Product.Id)).Ok(), user => user.id == scene.Member.UserId);
    }

    [Fact]
    public async Task Conversations_are_pinned_ordered_and_unpinned()
    {
        var scene = await ChatScene.CreateAsync(test, _chat);
        var second = (await _chat.Groups.CreateGroupAsync(scene.Owner, new CreateGroupDto { ProductId = scene.Product.Id, Name = "B", UserIds = [scene.Member.UserId] })).Ok().Id;
        var pin = new PinConversationRequestDto { ProductId = scene.Product.Id };
        (await _chat.Preferences.PinAsync(scene.Owner, scene.GroupId, pin)).Ok();
        (await _chat.Preferences.PinAsync(scene.Owner, second, pin)).Ok();
        (await _chat.Preferences.UpdatePinOrderAsync(scene.Owner, new UpdatePinnedConversationOrderDto
        {
            ProductId = scene.Product.Id,
            Items = [new() { ConversationId = second, SortOrder = 1 }, new() { ConversationId = scene.GroupId, SortOrder = 2 }]
        })).Ok();
        Assert.Equal([second, scene.GroupId], (await _chat.Conversations.GetPinnedConversationsAsync(scene.Owner, scene.Product.Id, default)).Ok().Select(group => group.id));

        (await _chat.Preferences.UnpinAsync(scene.Owner, second)).Ok();
        Assert.Equal([scene.GroupId], (await _chat.Conversations.GetPinnedConversationsAsync(scene.Owner, scene.Product.Id, default)).Ok().Select(group => group.id));
        Assert.True((await _chat.Preferences.PinAsync(scene.Owner, second, pin)).Ok().IsPinned);
    }

    [Fact]
    public async Task Messages_are_paged_edited_read_and_deleted()
    {
        var scene = await ChatScene.CreateAsync(test, _chat);
        var ids = new List<int>();
        for (var i = 0; i < 5; i++)
            ids.Add(await _chat.SendAsync(scene.Owner, scene.GroupId, "m" + i, i == 4 ? ids[0] : null));
        await _chat.Conversations.MarkAsReadAsync(scene.Member, scene.GroupId);

        var page = (await _chat.Messages.GetMessagesAsync(scene.Owner, scene.GroupId, null, 2)).Ok();
        Assert.True(page.HasMore);
        Assert.Equal(["m3", "m4"], page.Items.Select(message => message.message));
        Assert.Equal((true, 1, "m0"), (page.Items[1].isRead, page.Items[1].readCount, page.Items[1].replyToMessage));
        var rest = (await _chat.Messages.GetMessagesAsync(scene.Owner, scene.GroupId, page.OldestMessageId, 10)).Ok();
        Assert.Equal((false, 3), (rest.HasMore, rest.Items.Count));

        Assert.Equal(ChatErrorKind.NotFound, (await _chat.Messages.EditAsync(scene.Member, ids[1], new() { Message = "x" })).Error?.Kind);
        Assert.NotNull((await _chat.Messages.EditAsync(scene.Owner, ids[1], new() { Message = "yeni" })).Ok().EditedAt);
        (await _chat.Pins.PinAsync(scene.Member, ids[1], default)).Ok();
        (await _chat.ReactionService.ToggleAsync(scene.Member, new() { MessageId = ids[1], Emoji = "👍" })).Ok();
        Assert.NotNull((await _chat.Messages.DeleteAsync(scene.Owner, ids[1])).Ok().DeletedAt);
        Assert.Empty((await _chat.Pins.GetPinnedMessagesAsync(scene.Owner, scene.GroupId, default)).Ok());
        var deleted = (await _chat.Messages.GetMessagesAsync(scene.Owner, scene.GroupId, null, 10)).Ok().Items[1];
        Assert.Equal(("", true, 0), (deleted.message, deleted.deletedAt.HasValue, deleted.reactions.Count));
    }

    [Fact]
    public async Task Search_treats_wildcards_as_text_and_counts_every_kind()
    {
        var scene = await ChatScene.CreateAsync(test, _chat);
        var taskId = await test.Data.TaskAsync(scene.Product, "Rapor %50_a");
        await _chat.SendAsync(scene.Owner, scene.GroupId, @"indirim %50_a [x] c:\yol");
        await _chat.SendAsync(scene.Owner, scene.GroupId, "indirim 5000a");
        (await _chat.Tasks.ShareAsync(scene.Owner, new() { GroupId = scene.GroupId, TaskId = taskId })).Ok();

        foreach (var text in new[] { "%50_a", "[x]", @"c:\yol", "INDIRIM %50" })
            Assert.Equal(1, (await SearchAsync(new() { Q = text, GroupId = scene.GroupId })).Total);
        var all = await SearchAsync(new() { ProductId = scene.Product.Id, From = scene.Owner.UserId, Sort = "oldest" });
        Assert.Equal((new ChatSearchCounts(2, 0, 1), 3), (all.Counts, all.Results.Count));
        Assert.Single((await SearchAsync(new() { GroupId = scene.GroupId, HasTask = true, Kind = "tasks" })).Results);
        Assert.Empty((await SearchAsync(new() { GroupId = scene.GroupId, HasFile = true })).Results);
        Assert.Empty((await SearchAsync(new() { GroupId = scene.GroupId, MentionsMe = true, Since = DateTime.Today.AddDays(-1), Until = DateTime.Today.AddDays(2) })).Results);

        async Task<ChatSearchResponse> SearchAsync(ChatMessageSearchQuery query) => (await _chat.Search.SearchAsync(scene.Owner, query, default)).Ok();
    }

    [Fact]
    public async Task Tasks_and_tickets_are_found_shared_and_listed_once()
    {
        var scene = await ChatScene.CreateAsync(test, _chat);
        var taskId = await test.Data.TaskAsync(scene.Product, @"Dosya c:\tmp");
        var departmentId = await test.Data.InsertAsync("INSERT INTO dbo.Departments (Product_ID, Name) VALUES (@Id, 'Destek')", scene.Product, "ID");
        var ticketId = await test.Data.InsertAsync("""
            INSERT INTO dbo.Support_Tickets (Product_ID, Title, Description, Created_By, To_Department, Is_Deleted)
            VALUES (@Id, @title, '', @OwnerUserId, @departmentId, 0)
            """, new { scene.Product.Id, title = "Yazıcı bozuk", scene.Product.OwnerUserId, departmentId }, "ID");
        await test.Data.ExecuteAsync("INSERT INTO dbo.Department_Users (Department_ID, User_ID) VALUES (@departmentId, @UserId)", new { departmentId, scene.Owner.UserId });

        Assert.Equal(taskId, Assert.Single((await _chat.Tasks.FindTasksAsync(scene.Owner, scene.Product.Id, @"c:\t")).Ok()).taskId);
        Assert.Equal(taskId, Assert.Single((await _chat.Tasks.FindTasksAsync(scene.Owner, scene.Product.Id, "")).Ok()).taskId);
        Assert.Equal(taskId, (await _chat.Tasks.GetTaskAsync(scene.Owner, taskId)).Ok().taskId);
        Assert.Equal(ticketId, Assert.Single((await _chat.Tickets.FindTicketsAsync(scene.Owner, scene.Product.Id, "yazıcı")).Ok()).id);
        Assert.Equal(ticketId, Assert.Single((await _chat.Tickets.FindTicketsAsync(scene.Owner, scene.Product.Id, "")).Ok()).id);
        Assert.Equal(ticketId, (await _chat.Tickets.GetTicketAsync(scene.Owner, ticketId)).Ok().id);

        for (var i = 0; i < 2; i++)
        {
            (await _chat.Tasks.ShareAsync(scene.Owner, new() { GroupId = scene.GroupId, TaskId = taskId })).Ok();
            (await _chat.Tickets.ShareAsync(scene.Owner, new() { GroupId = scene.GroupId, TicketId = ticketId })).Ok();
        }
        // The reference as the web client sends it, twice, next to a text that only looks like one.
        for (var i = 0; i < 2; i++)
            await _chat.SendAsync(scene.Owner, scene.GroupId, $$$"""{"type":"task","task":{"taskId":{{{taskId}}}}}""");
        await _chat.SendAsync(scene.Owner, scene.GroupId, "{ not json");
        // Valid JSON whose escapes PostgreSQL cannot turn into text.
        await _chat.SendAsync(scene.Owner, scene.GroupId, """{"type":"task","task":{"taskId":"\u0000"}}""");
        await _chat.SendAsync(scene.Owner, scene.GroupId, """{"x":"\ud800"}""");

        var shared = (await _chat.Conversations.GetSharedItemsAsync(scene.Owner, scene.GroupId, default)).Ok();
        Assert.Equal((taskId, "Ada Lovelace"), (Assert.Single(shared.tasks).taskId, shared.tasks[0].sharedByName));
        Assert.Equal((ticketId, "Ada Lovelace"), (Assert.Single(shared.tickets).id, shared.tickets[0].sharedByName));
    }

    [Theory]
    [InlineData(null)]
    // Messages of earlier versions.
    [InlineData("""{"Type":"task","Task":{"taskId":#,"referenceOnly":true}}""")]
    public async Task Shared_task_is_listed_among_the_shared_items(string? storedMessage)
    {
        var scene = await ChatScene.CreateAsync(test, _chat);
        var taskId = await test.Data.TaskAsync(scene.Product);
        (await _chat.Tasks.ShareAsync(scene.Owner, new() { GroupId = scene.GroupId, TaskId = taskId })).Ok();
        if (storedMessage != null)
            await test.Data.ExecuteAsync(
                "UPDATE dbo.ChatMessages SET Message = @message WHERE GroupId = @GroupId",
                new { message = storedMessage.Replace("#", taskId.ToString()), scene.GroupId });
        Assert.Equal(taskId, Assert.Single((await _chat.Conversations.GetSharedItemsAsync(scene.Owner, scene.GroupId, default)).Ok().tasks).taskId);
    }

    [Fact]
    public async Task Group_changes_are_written_into_the_conversation()
    {
        var scene = await ChatScene.CreateAsync(test, _chat);
        var third = await ChatScene.CallerAsync(test, scene.Product.Id);
        Assert.IsType<GroupChangedResponse>((await _chat.Activity.AddMemberAsync(scene.Owner, new() { GroupId = scene.GroupId, UserId = third.UserId })).Ok());
        Assert.IsType<GroupMemberUnchangedResponse>((await _chat.Activity.AddMemberAsync(scene.Owner, new() { GroupId = scene.GroupId, UserId = third.UserId })).Ok());
        Assert.IsType<GroupChangedResponse>((await _chat.Activity.RenameAsync(scene.Owner, new() { GroupId = scene.GroupId, Name = "Yeni ad" })).Ok());
        Assert.IsType<GroupNameUnchangedResponse>((await _chat.Activity.RenameAsync(scene.Owner, new() { GroupId = scene.GroupId, Name = "Yeni ad" })).Ok());
        Assert.IsType<GroupPhotoUnchangedResponse>((await _chat.Activity.ChangePhotoAsync(scene.Owner, new() { GroupId = scene.GroupId, PhotoUrl = null })).Ok());

        var now = DateTimeOffset.UtcNow;
        await _chat.CallSummaries.WriteAsync(
            new CallSummary(Guid.NewGuid(), scene.GroupId, scene.Product.Id, scene.Product.AccountId, scene.Owner.UserId, now.AddMinutes(-5), now, [scene.Owner.UserId]),
            default);
        var texts = (await _chat.Messages.GetMessagesAsync(third, scene.GroupId, null, 10)).Ok().Items.Select(message => message.message).ToList();
        Assert.Equal(3, texts.Count);
        Assert.Contains("call_ended", texts[^1]);

        (await _chat.Groups.RemoveMemberAsync(scene.Owner, new() { GroupId = scene.GroupId, UserId = third.UserId })).Ok();
        Assert.Equal(ChatErrorKind.Forbidden, (await _chat.Messages.GetMessagesAsync(third, scene.GroupId, null, 10)).Error?.Kind);
        await _chat.Preferences.MuteAsync(scene.Member, scene.GroupId, default);
        Assert.True((await _chat.Groups.DeleteGroupAsync(scene.Owner, scene.GroupId, default)).Ok().Deleted);
        Assert.DoesNotContain((await _chat.Conversations.GetConversationsAsync(scene.Owner, scene.Product.Id, default)).Ok(), group => group.id == scene.GroupId);
    }

    [Fact]
    public async Task Polls_are_created_voted_on_and_listed()
    {
        var scene = await ChatScene.CreateAsync(test, _chat);
        var poll = (await _chat.PollService.CreateAsync(
            scene.Owner,
            new() { GroupId = scene.GroupId, Question = "Hangisi?", Options = ["A", "B"], ExpiresAt = DateTime.Now.AddDays(2) })).Ok();
        Assert.Equal(["A", "B"], poll.Options.Select(option => option.Text));

        (await _chat.PollService.VoteAsync(scene.Owner, new() { PollId = poll.Id, OptionId = poll.Options[1].Id })).Ok();
        Assert.Equal(
            new ChatPollVoteResult(poll.Id, scene.GroupId, poll.Options[1].Id, 2, 2, true, null),
            await _chat.Polls.AddVoteAsync(poll.Id, poll.Options[1].Id, scene.Member.UserId));
        Assert.Equal(ChatPollVoteErrors.OptionDoesNotBelongToPoll, (await _chat.Polls.AddVoteAsync(poll.Id, int.MaxValue, scene.Member.UserId)).Error);
        Assert.Equal(ChatPollVoteErrors.PollNotFound, (await _chat.Polls.AddVoteAsync(int.MaxValue, 1, scene.Member.UserId)).Error);

        var read = (await _chat.PollService.GetAsync(scene.Member, poll.Id)).Ok();
        Assert.Equal((2, 0, 2, true), (read.TotalVotes, read.Options[0].VoteCount, read.Options[1].VoteCount, read.Options[1].HasUserVoted));
        (await _chat.PollService.RemoveVoteAsync(scene.Member, new() { PollId = poll.Id })).Ok();
        Assert.Equal(1, Assert.Single((await _chat.PollService.GetGroupPollsAsync(scene.Owner, scene.GroupId)).Ok()).TotalVotes);
        Assert.Null(await _chat.Polls.RemoveVoteAsync(poll.Id, scene.Member.UserId));
    }

    [Fact]
    public async Task Reactions_and_pins_are_added_and_removed()
    {
        var scene = await ChatScene.CreateAsync(test, _chat);
        var id = await _chat.SendAsync(scene.Owner, scene.GroupId, "sabit");
        var toggle = new ToggleReactionDto { MessageId = id, Emoji = "🎉" };
        (await _chat.ReactionService.ToggleAsync(scene.Owner, toggle)).Ok();
        (await _chat.ReactionService.ToggleAsync(scene.Member, toggle)).Ok();
        (await _chat.ReactionService.ToggleAsync(scene.Member, new() { MessageId = id, Emoji = "👍" })).Ok();
        Assert.Equal([1, 2], (await _chat.ReactionService.GetReactionsAsync(scene.Owner, id)).Ok().Select(group => group.Count).Order());
        (await _chat.ReactionService.ToggleAsync(scene.Member, toggle)).Ok();
        var summary = (await _chat.Messages.GetMessagesAsync(scene.Owner, scene.GroupId, null, 5)).Ok().Items.Single().reactions;
        Assert.Equal([("🎉", 1, true), ("👍", 1, false)], summary.OrderBy(row => row.emoji == "👍").Select(row => (row.emoji, row.count, row.hasReacted)));

        Assert.True((await _chat.Pins.PinAsync(scene.Member, id, default)).Ok().Pinned);
        Assert.True((await _chat.Pins.PinAsync(scene.Owner, id, default)).Ok().Pinned);
        var pinned = Assert.Single((await _chat.Pins.GetPinnedMessagesAsync(scene.Owner, scene.GroupId, default)).Ok());
        Assert.Equal((scene.Member.UserId, "sabit"), (pinned.PinnedBy, pinned.Message));
        Assert.False((await _chat.Pins.UnpinAsync(scene.Owner, id, default)).Ok().Pinned);
        Assert.Empty((await _chat.Pins.GetPinnedMessagesAsync(scene.Owner, scene.GroupId, default)).Ok());
    }

    [Fact]
    public async Task Presence_store_keeps_the_choice_and_lists_only_visible_conversations()
    {
        var scene = await ChatScene.CreateAsync(test, _chat);
        var store = _chat.Presence;
        Assert.Equal(("Online", 0L), await store.GetAvailabilityAsync(scene.Owner.UserId));
        Assert.Equal(1, await store.SaveAvailabilityAsync(scene.Owner.UserId, "Away"));
        Assert.Equal(2, await store.SaveAvailabilityAsync(scene.Owner.UserId, "Busy"));
        Assert.Equal(("Busy", 2L), await store.GetAvailabilityAsync(scene.Owner.UserId));
        Assert.Equal(scene.Owner.Username, await store.GetUsernameAsync(scene.Owner.UserId));
        Assert.Equal([scene.GroupId], await store.GetActiveConversationIdsAsync(scene.Member.UserId));

        var members = await store.GetMembersAsync(scene.Member.UserId, [scene.GroupId], default);
        Assert.Equal(
            [(scene.Owner.UserId, "Busy", 2L), (scene.Member.UserId, "Online", 0L)],
            members!.OrderBy(row => row.UserId).Select(row => (row.UserId, row.Preference, row.Version)));
        Assert.Null(await store.GetMembersAsync(await test.Data.UserAsync(), [scene.GroupId], default));
    }

    [Fact]
    public async Task Durable_message_is_saved_once_with_its_mentions()
    {
        var scene = await ChatScene.CreateAsync(test, _chat);
        var chat = new ChatServices(test.ConfigurationWith(("Chat:DurableMessages:Enabled", "true"), ("Notifications:TransactionalOutbox:Enabled", "true")));
        var reply = await _chat.SendAsync(scene.Owner, scene.GroupId, "soru");
        var message = new SendMessageDto
        {
            GroupId = scene.GroupId,
            Message = "cevap @" + scene.Member.Username,
            ReplyToMessageId = reply,
            ClientMessageId = "Key-1",
            IdempotencyVersion = 1
        };

        var first = await chat.Sender.SendAsync(scene.Owner, message, default);
        var again = await chat.Sender.SendAsync(scene.Owner, message, default);
        Assert.Equal((false, true), (first.Replayed, again.Replayed));
        Assert.Equal(first.Result.Ok().id, again.Result.Ok().id);
        Assert.Equal(1, await test.Data.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.ChatMessageMentions WHERE MessageId=@id", new { id = int.Parse(first.Result.Ok().id) }));

        await RefusedAsync(409, "başka metin", "Key-1", null);
        await RefusedAsync(400, "x", "Key-3", int.MaxValue);
        Assert.False((await chat.Mutations.CreateOrReplayMessageAsync(scene.GroupId, scene.Owner.UserId, "küçük harf", null, "key-1")).Replayed); // keys keep their case
        await test.Data.ExecuteAsync("DELETE FROM dbo.ChatGroupMembers WHERE GroupId=@GroupId AND UserId=@UserId", new { scene.GroupId, scene.Owner.UserId });
        await RefusedAsync(403, "x", "Key-4", null);

        async Task RefusedAsync(int status, string body, string key, int? replyId) => Assert.Equal(status,
            (await Assert.ThrowsAsync<DurableChatException>(() => chat.Mutations.CreateOrReplayMessageAsync(scene.GroupId, scene.Owner.UserId, body, replyId, key))).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Mentioning_yourself_tells_nobody(bool durable)
    {
        var scene = await ChatScene.CreateAsync(test, _chat);
        var chat = new ChatServices(test.ConfigurationWith(("Chat:DurableMessages:Enabled", durable ? "true" : "false")));
        var message = new SendMessageDto
        {
            GroupId = scene.GroupId,
            Message = $"@{scene.Owner.Username} @{scene.Member.Username}",
            ClientMessageId = durable ? "self" : null,
            IdempotencyVersion = durable ? 1 : null
        };

        Assert.Equal(durable ? ChatSendOutcome.DurableV1 : ChatSendOutcome.Legacy, (await chat.Sender.SendAsync(scene.Owner, message, default)).Durability);
        Assert.Equal([scene.Member.UserId], chat.Notifications.Messages.SelectMany(sent => sent.UserIds));
    }

    [Fact]
    public async Task Durable_message_describes_a_file_of_the_conversation()
    {
        var scene = await ChatScene.CreateAsync(test, _chat);
        var fileId = await test.Data.InsertAsync("""
            INSERT INTO dbo.CDN_Files (Product_ID, Uploaded_By, Module, Entity_ID, Original_Name, Stored_Name, File_Path, Mime_Type, File_Size, Is_Deleted)
            VALUES (@product, @UserId, 'chat', @GroupId, 'çizim.png', 's.png', 'p/s.png', 'image/png', 12, 0)
            """, new { product = scene.Product.Id, scene.Owner.UserId, scene.GroupId }, "ID");
        var body = $"{{\"type\":\"cdn_file\",\"file\":{{\"id\":{fileId}}}}}";
        var saved = await _chat.Mutations.CreateOrReplayMessageAsync(scene.GroupId, scene.Owner.UserId, body, null, "file");
        Assert.Contains("image/png", await test.Data.ScalarAsync<string>("SELECT Message FROM dbo.ChatMessages WHERE Id=@MessageId", new { saved.MessageId }));
        Assert.True((await _chat.Mutations.CreateOrReplayMessageAsync(scene.GroupId, scene.Owner.UserId, body, null, "file")).Replayed);
    }

    [Fact]
    public async Task Parallel_requests_open_one_direct_conversation()
    {
        var scene = await ChatScene.CreateAsync(test, _chat);
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => _chat.Groups.CreateDirectConversationAsync(
            i % 2 == 0 ? scene.Owner : scene.Member, new() { ProductId = scene.Product.Id, Usernames = [scene.Owner.Username!, scene.Member.Username!] })));
        Assert.Single(results.Select(result => result.Ok().Id).Distinct());
    }

    [Fact]
    public async Task Parallel_repeats_of_a_durable_message_save_it_once()
    {
        var scene = await ChatScene.CreateAsync(test, _chat);
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            _chat.Mutations.CreateOrReplayMessageAsync(scene.GroupId, scene.Owner.UserId, "tek", null, "same")));
        Assert.Single(results.Select(result => result.MessageId).Distinct());
        Assert.Single(results, result => !result.Replayed);
    }

    [Fact]
    public async Task Parallel_pins_do_not_pass_the_limit()
    {
        var scene = await ChatScene.CreateAsync(test, _chat);
        var ids = new List<int>();
        for (var i = 0; i < 51; i++)
            ids.Add(await _chat.Mutations.InsertMessageAsync(scene.GroupId, scene.Owner.UserId, "p" + i, null));
        foreach (var id in ids.Take(49))
            (await _chat.Pins.PinAsync(scene.Owner, id, default)).Ok();

        // Another request has pinned the last message that fits, but has not committed yet.
        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        Assert.True(await transaction.LockAsync($"TaskRite:ChatMessagePins:{scene.GroupId}", TimeSpan.FromSeconds(5)));
        await connection.ExecuteAsync("""
            INSERT INTO dbo.ChatMessagePins (MessageId, GroupId, PinnedBy, PinnedAt)
            VALUES (@id, @GroupId, @UserId, @now)
            """,
            new { id = ids[49], scene.GroupId, scene.Owner.UserId, now = DateTime.Now }, transaction);
        var pinning = _chat.Pins.PinAsync(scene.Owner, ids[50], default);
        await Task.Delay(300);
        Assert.False(pinning.IsCompleted);
        await transaction.CommitAsync();
        Assert.NotNull((await pinning).Error);
        Assert.Equal(50, (await _chat.Pins.GetPinnedMessagesAsync(scene.Owner, scene.GroupId, default)).Ok().Count);
    }

    [Fact]
    public async Task Parallel_votes_of_one_person_count_once()
    {
        var scene = await ChatScene.CreateAsync(test, _chat);
        var poll = await _chat.Polls.CreatePollAsync(scene.GroupId, scene.Owner.UserId, "?", ["A", "B"]);
        var votes = await InParallelAsync(i => _chat.Polls.AddVoteAsync(poll.Id, poll.Options[i % 2].Id, scene.Member.UserId));
        Assert.Single(votes, vote => vote.Success);
        Assert.Equal(1, (await _chat.Polls.GetPollAsync(poll.Id, scene.Member.UserId))!.TotalVotes);
    }

    [Fact]
    public async Task Parallel_toggles_of_a_reaction_cancel_each_other()
    {
        var scene = await ChatScene.CreateAsync(test, _chat);
        var id = await _chat.SendAsync(scene.Owner, scene.GroupId, "tepki");
        foreach (var result in await InParallelAsync(_ => _chat.ReactionService.ToggleAsync(scene.Member, new() { MessageId = id, Emoji = "👍" })))
            result.Ok();
        Assert.Empty((await _chat.ReactionService.GetReactionsAsync(scene.Owner, id)).Ok()); // an even number of toggles
    }

    [Fact]
    public async Task Parallel_mutes_all_succeed()
    {
        var scene = await ChatScene.CreateAsync(test, _chat);
        foreach (var result in await InParallelAsync(_ => _chat.Preferences.MuteAsync(scene.Member, scene.GroupId, default)))
            Assert.True(result.Ok().IsMuted);
    }

    [Fact]
    public async Task Parallel_requests_add_a_member_once()
    {
        var scene = await ChatScene.CreateAsync(test, _chat);
        var third = await ChatScene.CallerAsync(test, scene.Product.Id);
        var added = await InParallelAsync(_ => _chat.Activity.AddMemberAsync(scene.Owner, new() { GroupId = scene.GroupId, UserId = third.UserId }));
        Assert.Single(added, result => result.Ok() is GroupChangedResponse);
    }

    [Fact]
    public async Task Parallel_choices_of_availability_each_get_their_own_version()
    {
        var userId = await test.Data.UserAsync();
        var versions = await InParallelAsync(_ => _chat.Presence.SaveAvailabilityAsync(userId, "Away"));
        Assert.Equal(Enumerable.Range(1, 8).Select(i => (long)i), versions.Order());
    }

    /// <summary>The number of a message is given out before its commit, so a newer message may become visible first.</summary>
    [Fact]
    public async Task Marking_as_read_does_not_pass_a_message_that_is_still_being_saved()
    {
        var scene = await ChatScene.CreateAsync(test, _chat);
        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync(ChatShareMessages.InsertSql(connection.Dialect()),
            new { scene.GroupId, scene.Owner.UserId, Message = "önce", SentAt = DateTime.Now }, transaction);
        await _chat.SendAsync(scene.Owner, scene.GroupId, "sonra");
        var marking = _chat.Queries.MarkGroupMessagesReadAsync(scene.GroupId, scene.Member.UserId);
        await Task.Delay(300);
        await transaction.CommitAsync();
        await marking;
        var unread = await test.Data.ScalarAsync<int>("""
            SELECT COUNT(*) FROM dbo.ChatMessages m WHERE m.GroupId=@GroupId
            AND NOT EXISTS (SELECT 1 FROM dbo.ChatMessageReads r WHERE r.ChatMessageId=m.Id AND r.UserId=@UserId)
            """, new { scene.GroupId, scene.Member.UserId });
        Assert.Equal(unread, (await _chat.ConversationAsync(scene.Member, scene.Product.Id, scene.GroupId)).unreadCount);
        Assert.Equal(unread, await _chat.Queries.MarkGroupMessagesReadAsync(scene.GroupId, scene.Member.UserId));
        Assert.Equal(0, (await _chat.ConversationAsync(scene.Member, scene.Product.Id, scene.GroupId)).unreadCount);
    }

    [Fact]
    public async Task Sending_waits_for_a_removal_of_the_sender_that_is_not_committed_yet()
    {
        var scene = await ChatScene.CreateAsync(test, _chat);
        await using var connection = await test.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = $"DELETE FROM dbo.ChatGroupMembers WHERE GroupId={scene.GroupId} AND UserId={scene.Member.UserId}";
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }
        var sending = _chat.Mutations.InsertMessageAsync(scene.GroupId, scene.Member.UserId, "geç", null);
        await Task.Delay(300);
        Assert.False(sending.IsCompleted);
        await transaction.CommitAsync();
        Assert.Equal(403, (await Assert.ThrowsAsync<DurableChatException>(() => sending)).Status);
    }

    private static Task<T[]> InParallelAsync<T>(Func<int, Task<T>> work) => Task.WhenAll(Enumerable.Range(0, 8).Select(work));
}
