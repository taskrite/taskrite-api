using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Calendar.Models;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Products;
using TaskRite.Api.Application.Products.Models;
using TaskRite.Api.Hubs;
using TaskRite.Api.Infrastructure.Calendar;
using TaskRite.Api.Infrastructure.Products;
using TaskRite.Api.Infrastructure.SupportTickets;
using TaskRite.Api.Infrastructure.Tasks;
using Xunit;

namespace TaskRite.Api.IntegrationTests;

/// <summary>
/// Members change only their own content unless a permission says otherwise.
/// User A owns and manages the product; user B is an ordinary member.
/// </summary>
public sealed class ContentOwnershipSqlTests(SqlServerIntegrationFixture fixture) : IClassFixture<SqlServerIntegrationFixture>
{
    [Fact]
    public async Task A_comment_is_deleted_by_its_author_or_a_member_who_may_delete_tasks()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var comments = new TaskCommentService(
            fixture.Configuration,
            new RecordingHubContext<GeneralHub>(),
            NullLogger<TaskCommentService>.Instance);
        async Task<int> Add(int userId)
            => (await comments.AddCommentAsync(data.ExistingTaskId, userId, new() { Text = "Synthetic" })).Value!.Id;
        Task<OperationResult> Delete(int id, int userId) => comments.DeleteCommentAsync(data.ExistingTaskId, id, userId);
        Task<int> Count(int id) => sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.TaskComments WHERE Id=@id", new { id });

        var ofManager = await Add(data.UserAId);
        Assert.Equal(OperationErrorType.Forbidden, (await Delete(ofManager, data.UserBId)).ErrorType);
        Assert.Equal(1, await Count(ofManager));

        var ofMember = await Add(data.UserBId);
        Assert.True((await Delete(ofMember, data.UserBId)).Succeeded);
        Assert.Equal(0, await Count(ofMember));
        Assert.True((await Delete(ofMember, data.UserBId)).Succeeded);

        var moderated = await Add(data.UserBId);
        Assert.True((await Delete(moderated, data.UserAId)).Succeeded);
        Assert.Equal(0, await Count(moderated));

        await AllowAsync(sql, data, "Can_Delete_Tasks");
        Assert.True((await Delete(ofManager, data.UserBId)).Succeeded);
        Assert.Equal(0, await Count(ofManager));
    }

    [Fact]
    public async Task An_attachment_is_deleted_by_its_uploader_or_a_member_who_may_delete_tasks()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var attachments = new TaskAttachmentService(fixture.Configuration, NullLogger<TaskAttachmentService>.Instance);
        async Task<int> Add(int userId)
            => (await attachments.AddAttachmentAsync(
                data.ExistingTaskId,
                userId,
                new() { Name = "a.txt", Url = "https://example.invalid/a.txt" })).Value!.Id;
        async Task<OperationErrorType?> Delete(int id, int userId)
        {
            var result = await attachments.DeleteAttachmentAsync(data.ExistingTaskId, id, userId);
            return result.Succeeded ? null : result.ErrorType;
        }

        var ofManager = await Add(data.UserAId);
        Assert.Equal(OperationErrorType.Forbidden, await Delete(ofManager, data.UserBId));
        Assert.Equal(
            1,
            await sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.TaskAttachments WHERE Id=@ofManager", new { ofManager }));

        var ofMember = await Add(data.UserBId);
        Assert.Null(await Delete(ofMember, data.UserBId));
        Assert.Equal(OperationErrorType.NotFound, await Delete(ofMember, data.UserBId));
        Assert.Null(await Delete(await Add(data.UserBId), data.UserAId));

        await AllowAsync(sql, data, "Can_Delete_Tasks");
        Assert.Null(await Delete(ofManager, data.UserBId));
    }

    [Fact]
    public async Task A_ticket_reply_is_deleted_by_its_author_or_a_member_who_may_assign_tickets()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var ticket = await sql.ExecuteScalarAsync<int>("""
            INSERT dbo.Support_Tickets(Product_ID,Title,Created_By,Assigned_To,Status,Priority,Is_Deleted)
            VALUES(@Product,'Synthetic reply owner',@Author,@Assignee,'open','medium',0);
            SELECT CAST(SCOPE_IDENTITY() AS int);
            """, new { Product = data.ProductAId, Author = data.UserAId, Assignee = data.UserBId });
        var replies = new SupportTicketResponseRepository(fixture.Configuration);
        Task<int> Add(int userId) => sql.ExecuteScalarAsync<int>(
            """
            INSERT dbo.Support_Ticket_Responses(Ticket_ID,Content,Created_By,Is_Deleted)
            VALUES(@ticket,'Synthetic reply',@userId,0);
            SELECT CAST(SCOPE_IDENTITY() AS int)
            """,
            new { ticket, userId });
        Task<string?> Delete(int id, int userId) => replies.DeleteResponseAsync(data.ProductAId, ticket, id, userId, new());

        try
        {
            var ofManager = await Add(data.UserAId);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Delete(ofManager, data.UserBId));
            Assert.False(await sql.ExecuteScalarAsync<bool>(
                "SELECT Is_Deleted FROM dbo.Support_Ticket_Responses WHERE ID=@ofManager",
                new { ofManager }));
            Assert.Equal(
                0,
                await sql.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM dbo.Support_Ticket_History WHERE Ticket_ID=@ticket",
                    new { ticket }));

            Assert.NotNull(await Delete(await Add(data.UserBId), data.UserBId));
            Assert.NotNull(await Delete(await Add(data.UserBId), data.UserAId));

            await AllowAsync(sql, data, "Can_Assign_Support_Tickets");
            Assert.NotNull(await Delete(ofManager, data.UserBId));
        }
        finally
        {
            await sql.ExecuteAsync("""
                DELETE dbo.Support_Ticket_History
                WHERE Ticket_ID=@ticket;
                DELETE dbo.Support_Ticket_Responses
                WHERE Ticket_ID=@ticket;
                DELETE dbo.Support_Tickets
                WHERE ID=@ticket
                """, new { ticket });
        }
    }

    [Fact]
    public async Task A_calendar_note_is_edited_only_by_its_author()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var calendar = new CalendarRepository(fixture.Configuration);
        var start = DateTime.UtcNow.AddDays(1);
        var meeting = await calendar.CreateEventAsync(
            new()
            {
                ProductId = data.ProductAId,
                Title = "Synthetic meeting",
                StartDateTime = start,
                EndDateTime = start.AddHours(1),
                Visibility = "Company",
                ParticipantUserIds = [data.UserBId]
            },
            data.UserAId);
        Task<string?> Text(int note)
            => sql.ExecuteScalarAsync<string?>("SELECT Note FROM dbo.CalendarEventNotes WHERE Id=@note", new { note });

        try
        {
            var ofMember = await calendar.AddNoteAsync(meeting, data.UserBId, "First");
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => calendar.UpdateNoteAsync(
                meeting,
                ofMember,
                data.UserAId,
                "Changed by another user"));
            Assert.Equal("First", await Text(ofMember));

            await calendar.UpdateNoteAsync(meeting, ofMember, data.UserBId, "Second");
            Assert.Equal("Second", await Text(ofMember));
        }
        finally
        {
            await sql.ExecuteAsync("""
                DELETE dbo.CalendarEventReminders
                WHERE CalendarEventId=@meeting;
                DELETE dbo.CalendarEventNotes
                WHERE CalendarEventId=@meeting;
                DELETE dbo.CalendarEventParticipants
                WHERE CalendarEventId=@meeting;
                DELETE dbo.CalendarEvents
                WHERE Id=@meeting
                """, new { meeting });
        }
    }

    [Fact]
    public async Task Only_an_active_member_becomes_product_manager()
    {
        await using var data = await MobileTaskManagementFixture.CreateAsync(fixture);
        await using var sql = await fixture.OpenConnectionAsync();
        var products = new ProductRepository(fixture.Configuration, NullLogger<ProductRepository>.Instance);
        Task Assign(int userId)
            => products.UpdateProductAsync(
                data.ProductAId,
                new ProductUpdateDto { name = "Synthetic product", manager_user_id = userId, status = 1 });
        Task<int> Manager()
            => sql.ExecuteScalarAsync<int>("SELECT Manager_User_ID FROM dbo.Products WHERE ID=@id", new { id = data.ProductAId });
        Task SetRemoved(bool removed) => sql.ExecuteAsync("""
            UPDATE dbo.Product_Users
            SET IS_DELETED=@removed
            WHERE Product_ID=@product AND User_ID=@user
            """, new { removed, product = data.ProductAId, user = data.UserBId });

        await Assert.ThrowsAsync<ProductManagerNotEligibleException>(() => Assign(data.OutsiderUserId));
        await Assert.ThrowsAsync<ProductManagerNotEligibleException>(() => Assign(0));
        await SetRemoved(true);
        await Assert.ThrowsAsync<ProductManagerNotEligibleException>(() => Assign(data.UserBId));
        Assert.Equal(data.UserAId, await Manager());

        await SetRemoved(false);
        await Assign(data.UserBId);
        Assert.Equal(data.UserBId, await Manager());

        // Saving other fields keeps working when the current manager has left the team, and the owner can take over.
        await SetRemoved(true);
        await Assign(data.UserBId);
        await Assign(data.UserAId);
        Assert.Equal(data.UserAId, await Manager());
    }

    private static Task AllowAsync(SqlConnection sql, MobileTaskManagementFixture data, string permission)
        => sql.ExecuteAsync($"""
            UPDATE dbo.Product_User_Permissions SET {permission}=1 WHERE Product_ID=@product AND User_ID=@user;
            IF @@ROWCOUNT=0 INSERT dbo.Product_User_Permissions(Product_ID,User_ID,{permission}) VALUES(@product,@user,1);
            """, new { product = data.ProductAId, user = data.UserBId });
}
