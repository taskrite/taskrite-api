using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Application.Tasks.Models;
using TaskRite.Api.Controllers;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class TaskCommentResponseTests
{
    [Fact]
    public async Task CreateReturnsCanonicalAuthorAndPersistedTimestampInsteadOfClientUsername()
    {
        var saved = new TaskCommentCreateResult
        {
            Id = 61,
            Author = "Ada Lovelace",
            AuthorId = 17,
            AuthorUserId = 7,
            Text = "Reviewed",
            AvatarUrl = "/uploads/avatars/ada.png",
            ProfileImageUrl = "/uploads/avatars/ada.png",
            CreatedAt = new DateTime(2026, 10, 27, 12, 42, 18)
        };
        var service = new CommentServiceStub(OperationResult<TaskCommentCreateResult>.Success(saved));
        var controller = CreateController(service);
        var response = Assert.IsType<ObjectResult>(await controller.AddComment(1, new AddCommentRequest { Author = "ada-login", Text = "Reviewed" }));
        Assert.Equal(201, response.StatusCode);
        var body = JsonSerializer.SerializeToElement(response.Value);
        Assert.Equal("Ada Lovelace", body.GetProperty("author").GetString());
        Assert.Equal(7, body.GetProperty("authorUserId").GetInt32());
        Assert.Equal(17, body.GetProperty("authorId").GetInt32());
        Assert.Equal(saved.AvatarUrl, body.GetProperty("avatarUrl").GetString());
        Assert.Equal(saved.CreatedAt, body.GetProperty("createdAt").GetDateTime());
        Assert.Equal(7, service.UserId);
    }

    [Fact]
    public async Task DeniedCommentDoesNotReturnAnAuthorProfile()
    {
        var service = new CommentServiceStub(OperationResult<TaskCommentCreateResult>.Forbidden("Denied"));
        Assert.IsType<ForbidResult>(await CreateController(service).AddComment(1, new AddCommentRequest { Text = "Reviewed" }));
    }

    private static TasksController CreateController(ITaskCommentService service)
    {
        var controller = new TasksController(service, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!);
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "7") }, "test"))
            }
        };
        return controller;
    }

    private sealed class CommentServiceStub(OperationResult<TaskCommentCreateResult> result) : ITaskCommentService
    {
        public int UserId { get; private set; }

        public Task<OperationResult<TaskCommentCreateResult>> AddCommentAsync(int taskId, int userId, AddCommentRequest request)
        {
            UserId = userId;
            return Task.FromResult(result);
        }

        public Task<OperationResult> DeleteCommentAsync(int taskId, int commentId, int userId) => throw new NotSupportedException();
    }
}
