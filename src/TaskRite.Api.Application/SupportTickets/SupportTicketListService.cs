using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.SupportTickets.Models;

namespace TaskRite.Api.Application.SupportTickets;

public sealed class SupportTicketListService : ISupportTicketListService
{
    private const int MaxPage = 1_000_000;
    private const int MaxPageSize = 100;
    private const int MaxSearchLength = 200;

    private readonly ICurrentUserService _currentUser;
    private readonly IProductAccessService _productAccess;
    private readonly ISupportTicketListRepository _repository;
    private readonly InstallationTimeZone _timeZone;

    public SupportTicketListService(
        ICurrentUserService currentUser,
        IProductAccessService productAccess,
        ISupportTicketListRepository repository,
        InstallationTimeZone timeZone)
    {
        _currentUser = currentUser;
        _productAccess = productAccess;
        _repository = repository;
        _timeZone = timeZone;
    }

    public async Task<OperationResult<SupportTicketListResult>> ListAsync(int productId, SupportTicketListRequest request, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return OperationResult<SupportTicketListResult>.Unauthorized();
        if (!await _productAccess.HasAccessAsync(productId, _currentUser.UserId, cancellationToken))
            return OperationResult<SupportTicketListResult>.Forbidden("You don't have access to this product");

        var page = Math.Clamp(request.Page, 1, MaxPage);
        var pageSize = Math.Clamp(request.PageSize, 1, MaxPageSize);
        var departments = (await _repository.GetUserDepartmentsAsync(productId, _currentUser.UserId, cancellationToken)).ToList();
        if (request.DepartmentId.HasValue && !departments.Contains(request.DepartmentId.Value))
            return OperationResult<SupportTicketListResult>.Forbidden("You don't have access to that department");
        // Only the accessible list also shows the user's own tickets; every other list needs a department.
        if (request.Mode != SupportTicketListMode.Accessible && departments.Count == 0)
            return OperationResult<SupportTicketListResult>.Success(EmptyResult(request.Mode, page, pageSize));

        var statuses = SelectedStatuses(request);
        var policies = await _repository.GetSlaPoliciesAsync(productId, cancellationToken);
        var now = TurkeyTime.Now;
        var today = _timeZone.FromStored(now).Date;
        var query = new SupportTicketListQuery
        {
            Search = NormalizeSearch(request.Search),
            Sort = request.Sort,
            Now = now,
            TodayStart = _timeZone.ToStored(today),
            TodayEnd = _timeZone.ToStored(today.AddDays(1)),
            Policies = policies,
            Priority = request.Priority,
            Statuses = statuses,
            DepartmentIds = departments,
            ExactDepartmentId = request.DepartmentId,
            Mode = request.Mode,
            Scope = request.Scope,
            Page = page,
            PageSize = pageSize,
            IncludeTotalCount = request.Mode != SupportTicketListMode.Accessible,
            UserId = _currentUser.UserId
        };

        var result = await _repository.ListAsync(productId, query, cancellationToken);
        if (result.Summary is { } summary)
            summary.TimeZone = _timeZone.Id;
        foreach (var ticket in result.Tickets)
        {
            ticket.sla = TicketSlaCalculator.Calculate(ticket.createdAt, ticket.completedAt,
                ticket.status, ticket.priority, ticket.FirstOperationalResponseAt, policies, now);
        }

        return OperationResult<SupportTicketListResult>.Success(result);
    }

    private SupportTicketListResult EmptyResult(SupportTicketListMode mode, int page, int pageSize) => new()
    {
        Summary = mode == SupportTicketListMode.Scoped ? new SupportTicketQueueSummary { EvaluatedAt = TurkeyTime.Now, TimeZone = _timeZone.Id } : null,
        Tickets = Array.Empty<TicketListItemDto>(),
        TotalCount = 0,
        Page = page,
        PageSize = pageSize
    };

    /// <summary>The scoped queue filters on several statuses, the older lists on one. "all" means no filter.</summary>
    private static string[] SelectedStatuses(SupportTicketListRequest request)
    {
        if (request.Mode == SupportTicketListMode.Scoped)
        {
            return request.Statuses
                .Where(status => !string.IsNullOrWhiteSpace(status) && !IsAll(status))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        return IsAll(request.Status) ? [] : [request.Status];
    }

    private static bool IsAll(string value) => value.Equals("all", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeSearch(string? search)
    {
        var trimmed = (search ?? "").Trim();
        return trimmed.Length <= MaxSearchLength ? trimmed : trimmed[..MaxSearchLength];
    }
}
