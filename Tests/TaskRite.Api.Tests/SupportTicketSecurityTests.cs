using Microsoft.Extensions.Logging.Abstractions;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class SupportTicketSecurityTests
{
    private static ICurrentUserService User() => RemediationProxy.Stub<ICurrentUserService>((n, _) => n == "get_IsAuthenticated" ? true : 7);
    private static IProductAccessService Product(bool allowed = true) => RemediationProxy.Stub<IProductAccessService>((_, _) => Task.FromResult(allowed));

    [Theory]
    [InlineData("not-a-ticket-status", null)]
    [InlineData("", null)]
    [InlineData(null, "arbitrary-priority")]
    [InlineData(null, "")]
    public async Task Invalid_state_is_rejected_before_repository_access(string? status, string? priority)
    {
        var repo = RemediationProxy.Stub<ISupportTicketUpdateRepository>((_, _) => throw new Exception("Must not access repository"));
        var result = await new SupportTicketUpdateService(User(), Product(), repo).UpdateAsync(1, 2, new() { Status = status, Priority = priority });
        Assert.Equal(OperationErrorType.Validation, result.ErrorType);
    }

    [Theory]
    [InlineData("closed", "medium", false)]
    [InlineData("open", "critical", false)]
    [InlineData(" OPEN ", " MEDIUM ", true)]
    [InlineData(null, null, true)]
    public async Task Assignment_only_changes_no_protected_fields(string? status, string? priority, bool allowed)
    {
        bool written = false;
        var repo = UpdateRepository(false, true, () => written = true);
        var result = await new SupportTicketUpdateService(User(), Product(), repo).UpdateAsync(1, 2, new() { AssignedTo = 9, Status = status, Priority = priority });
        Assert.Equal(allowed, result.Succeeded);
        Assert.Equal(allowed, written);
        if (!allowed)
            Assert.Equal(OperationErrorType.Forbidden, result.ErrorType);
    }

    [Fact]
    public async Task Cross_product_update_never_touches_repository()
    {
        var repo = RemediationProxy.Stub<ISupportTicketUpdateRepository>((_, _) => throw new Exception("Must not access repository"));
        var result = await new SupportTicketUpdateService(User(), Product(false), repo).UpdateAsync(1, 2, new() { AssignedTo = 9 });
        Assert.Equal(OperationErrorType.Forbidden, result.ErrorType);
    }

    [Fact]
    public async Task Read_permission_does_not_grant_assignment()
    {
        var result = await new SupportTicketUpdateService(
            User(),
            Product(),
            UpdateRepository(true, false, () => throw new Exception("Must not write"))).UpdateAsync(1, 2, new() { AssignedTo = 9 });
        Assert.Equal(OperationErrorType.Forbidden, result.ErrorType);
    }

    [Fact]
    public async Task Optimistic_conflict_maps_to_conflict_not_success()
    {
        var result = await new SupportTicketUpdateService(
            User(),
            Product(),
            UpdateRepository(true, true, () => throw new SupportTicketConcurrencyException())).UpdateAsync(1, 2, new() { Status = "closed" });
        Assert.Equal(OperationErrorType.Conflict, result.ErrorType);
    }

    [Fact]
    public async Task Omitted_assignment_and_echoed_assignee_do_not_require_assignment_permission()
    {
        foreach (var specified in new[] { false, true })
        {
            UpdateSupportTicketRequest? written = null;
            var repo = RemediationProxy.Stub<ISupportTicketUpdateRepository>((n, a) => n switch
            {
                "CanAccessTicketAsync" => Task.FromResult(true),
                "GetStateAsync" => Task.FromResult<SupportTicketUpdateState?>(new() { OldStatus = "open", OldPriority = "medium", OldAssigned = 9, ToDepartmentId = 2 }),
                "GetActorContextAsync" => Task.FromResult(new TicketActorContext()),
                "UpdateAsync" => Capture((UpdateSupportTicketRequest)a[3]!),
                _ => throw new Exception("Unchanged assignment must not be authorized or revalidated: " + n)
            });
            Task<SupportTicketUpdateResult?> Capture(UpdateSupportTicketRequest request)
            {
                written = request;
                return Task.FromResult<SupportTicketUpdateResult?>(new() { NewStatus = "closed", StatusChanged = true });
            }
            var result = await new SupportTicketUpdateService(User(), Product(), repo).UpdateAsync(
                1,
                2,
                new() { Status = "closed", AssignedTo = specified ? 9 : null, AssignedToSpecified = specified });
            Assert.True(result.Succeeded);
            Assert.Equal(9, written!.AssignedTo);
        }
    }

    [Fact]
    public async Task Legacy_history_body_fields_are_hidden_without_mutating_repository_rows()
    {
        var rows = new TicketHistoryItemDto[] { new() { notes = "[[INTERNAL_NOTE]]private" }, new() { oldValue = "[[internal_note]]private" }, new() { newValue = "public" } };
        var repo = RemediationProxy.Stub<ISupportTicketHistoryRepository>((n, _) => n switch
        {
            "CanAccessTicketAsync" => Task.FromResult(true),
            "GetHistoryAsync" => Task.FromResult<IReadOnlyCollection<TicketHistoryItemDto>>(rows),
            _ => throw new Exception(n)
        });
        var result = await new SupportTicketHistoryService(User(), Product(), repo).GetHistoryAsync(1, 2);
        Assert.Equal("public", Assert.Single(result.Value!).newValue);
        Assert.Equal(3, rows.Length);
        Assert.Contains("private", rows[0].notes);
    }

    private static ISupportTicketUpdateRepository UpdateRepository(bool read, bool assign, Action write) => RemediationProxy.Stub<ISupportTicketUpdateRepository>((n, a) => n switch
    {
        "CanAccessTicketAsync" => Task.FromResult(read),
        "CanAssignTicketAsync" => Task.FromResult(assign),
        "GetStateAsync" => Task.FromResult<SupportTicketUpdateState?>(new() { OldStatus = "open", OldPriority = "medium", ToDepartmentId = 2 }),
        "IsUserInProductAsync" or "IsUserInDepartmentForProductAsync" => Task.FromResult(true),
        "GetActorContextAsync" => Task.FromResult(new TicketActorContext { DepartmentId = 1 }),
        "UpdateAsync" => Apply(write),
        _ => throw new Exception(n)
    });

    private static Task<SupportTicketUpdateResult?> Write() => Task.FromResult<SupportTicketUpdateResult?>(new() { NewStatus = "open", NewAssigned = 9, AssignmentChanged = true });

    private static Task<SupportTicketUpdateResult?> Apply(Action action)
    {
        action();
        return Write();
    }

    [Theory]
    [InlineData("[[INTERNAL_NOTE]]secret")]
    [InlineData(" \n [[internal_note]]secret")]
    [InlineData("Quote [[INTERNAL_NOTE]] reserved token")]
    public async Task Public_response_rejects_reserved_prefix(string content)
    {
        bool written = false;
        var repo = RemediationProxy.Stub<ISupportTicketResponseRepository>((n, _) => n switch
        {
            "CanAccessTicketAsync" => Task.FromResult(true),
            "GetActorContextAsync" => Task.FromResult(new TicketActorContext()),
            _ => ThrowWrite()
        });
        object ThrowWrite()
        {
            written = true;
            throw new Exception("No write expected");
        }
        var result = await new SupportTicketResponseService(User(), Product(), repo).AddAsync(1, 2, new() { Content = content });
        Assert.Equal(OperationErrorType.Validation, result.ErrorType);
        Assert.False(written);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(10)]
    public async Task Legacy_content_is_hidden_for_all_users(int userId)
    {
        var user = RemediationProxy.Stub<ICurrentUserService>((n, _) => n == "get_IsAuthenticated" ? true : userId);
        var repo = RemediationProxy.Stub<ISupportTicketDetailRepository>((n, _) => n switch
        {
            "CanAccessTicketAsync" => Task.FromResult(true),
            "GetTicketAsync" => Task.FromResult<SupportTicketDetailDto?>(new() { createdAt = DateTime.Now, status = "open", priority = "medium" }),
            "GetResponsesAsync" => Task.FromResult<IReadOnlyCollection<TicketResponseDto>>([
                new() { id = 1, content = "[[INTERNAL_NOTE]]secret" },
                new() { id = 2, content = "public" },
                new() { id = 3, content = " \n[[internal_note]]hidden" }
            ]),
            "GetAttachmentsAsync" => Task.FromResult<IReadOnlyCollection<TicketAttachmentDto>>([]),
            "GetLinkedTasksAsync" => Task.FromResult<IReadOnlyCollection<LinkedTaskDto>>([]),
            "GetSlaPoliciesAsync" => Task.FromResult<IReadOnlyDictionary<string, SupportTicketSlaPolicy>>(new Dictionary<string, SupportTicketSlaPolicy>()),
            _ => throw new Exception(n)
        });
        var work = RemediationProxy.Stub<IWorkItemAccessService>((_, _) => throw new Exception("No tasks"));
        var result = await new SupportTicketDetailService(user, Product(), repo, work).GetDetailAsync(1, 2);
        Assert.Equal("public", Assert.Single(result.Value!.Responses).content);
    }

    [Fact]
    public async Task Receipt_replay_skips_post_commit_integrations_and_reauthorizes()
    {
        int writes = 0, events = 0;
        bool access = true;
        var product = RemediationProxy.Stub<IProductAccessService>((_, _) => Task.FromResult(access));
        var repo = RemediationProxy.Stub<ISupportTicketCreateRepository>((n, _) => n switch
        {
            "GetActorContextAsync" => Task.FromResult(new TicketActorContext { DepartmentId = 1 }),
            "IsDepartmentInProductAsync" => Task.FromResult(true),
            "GetDepartmentNotificationTargetAsync" => Task.FromResult<DepartmentNotificationTarget?>(null),
            "CreateWithReceiptAsync" => Task.FromResult(new SupportTicketCreateWrite(42, Interlocked.Increment(ref writes) > 1)),
            _ => throw new Exception(n)
        });
        var realtime = RemediationProxy.Stub<ISupportTicketRealtimeNotifier>((_, _) =>
        {
            events++;
            throw new IOException("post-commit");
        });
        var email = RemediationProxy.Stub<IEmailDeliveryService>((_, _) => Task.CompletedTask);
        var service = new SupportTicketCreateService(User(), product, repo, email, NullLogger<SupportTicketCreateService>.Instance, realtime);
        CreateSupportTicketRequest Request() => new() { Title = " Fixture ", ToDepartment = 2, Priority = " HIGH ", IdempotencyKey = "same-key" };
        var first = await service.CreateAsync(1, Request());
        var retry = await service.CreateAsync(1, Request());
        Assert.True(first.Succeeded);
        Assert.True(retry.Succeeded);
        Assert.Equal(first.Value!.TicketId, retry.Value!.TicketId);
        Assert.Equal(1, events);
        access = false;
        var denied = await service.CreateAsync(1, Request());
        Assert.Equal(OperationErrorType.Forbidden, denied.ErrorType);
        Assert.Equal(2, writes);
    }

    [Fact]
    public async Task Receipt_conflict_is_not_reported_as_create_success()
    {
        var repo = RemediationProxy.Stub<ISupportTicketCreateRepository>((n, _) => n switch
        {
            "GetActorContextAsync" => Task.FromResult(new TicketActorContext { DepartmentId = 1 }),
            "IsDepartmentInProductAsync" => Task.FromResult(true),
            "CreateWithReceiptAsync" => Task.FromResult(new SupportTicketCreateWrite(42, true, true)),
            _ => throw new Exception(n)
        });
        var email = RemediationProxy.Stub<IEmailDeliveryService>((_, _) => throw new Exception("No dispatch"));
        var service = new SupportTicketCreateService(User(), Product(), repo, email, NullLogger<SupportTicketCreateService>.Instance);
        var result = await service.CreateAsync(1, new() { Title = "fixture", ToDepartment = 2, IdempotencyKey = "same-key" });
        Assert.Equal(OperationErrorType.Conflict, result.ErrorType);
    }
}
