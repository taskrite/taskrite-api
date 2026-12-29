using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.SupportTickets.Models;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class SupportLinkedTaskTests
{
    [Fact]
    public async Task Linked_task_status_is_only_returned_for_tasks_with_read_access()
    {
        var user = RemediationProxy.Stub<ICurrentUserService>((name, _) => name == "get_IsAuthenticated"
            ? true
            : name == "get_UserId" ? 7 : throw new InvalidOperationException(name));
        var product = RemediationProxy.Stub<IProductAccessService>((_, _) => Task.FromResult(true));
        var repository = RemediationProxy.Stub<ISupportTicketDetailRepository>((name, _) => name switch
        {
            "CanAccessTicketAsync" => Task.FromResult(true),
            "GetTicketAsync" => Task.FromResult<SupportTicketDetailDto?>(new() { createdAt = DateTime.Now, status = "open", priority = "medium" }),
            "GetResponsesAsync" => Task.FromResult<IReadOnlyCollection<TicketResponseDto>>([]),
            "GetAttachmentsAsync" => Task.FromResult<IReadOnlyCollection<TicketAttachmentDto>>([]),
            "GetLinkedTasksAsync" => Task.FromResult<IReadOnlyCollection<LinkedTaskDto>>([
                new(){Id=1,Title="Readable task",Status="In review",Assignee="Ada"},
                new(){Id=2,Title="Hidden task",Status="Private workflow",Assignee="Secret"}]),
            "GetSlaPoliciesAsync" => Task.FromResult<IReadOnlyDictionary<string, SupportTicketSlaPolicy>>(new Dictionary<string, SupportTicketSlaPolicy>()),
            _ => throw new InvalidOperationException(name)
        });
        var workItems = RemediationProxy.Stub<IWorkItemAccessService>((name, _) => name == "GetReadableTaskIdsAsync"
            ? Task.FromResult<IReadOnlySet<int>>(new HashSet<int> { 1 }) : throw new InvalidOperationException(name));
        var result = await new SupportTicketDetailService(user, product, repository, workItems).GetDetailAsync(10, 20);
        var task = Assert.Single(result.Value!.LinkedTasks);
        Assert.Equal(1, task.Id);
        Assert.Equal("In review", task.Status);
        Assert.Equal("Ada", task.Assignee);
    }
}
