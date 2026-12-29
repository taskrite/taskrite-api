using System.Data;
using System.Data.Common;
using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.DeliveryControl;
using TaskRite.Api.Application.DeliveryControl.Models;
using TaskRite.Api.Application.Products;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.DeliveryControl;

public sealed class DeliveryControlService : IDeliveryControlService
{
    private readonly TaskRiteDatabase _database;
    private readonly IConfiguration _configuration;
    private readonly ICurrentUserService _currentUser;
    private readonly IProductAccessService _productAccess;
    private readonly ISupportTicketListRepository _ticketRepository;

    public DeliveryControlService(IConfiguration configuration, ICurrentUserService currentUser, IProductAccessService productAccess, ISupportTicketListRepository ticketRepository)
    {
        _configuration = configuration;
        _database = TaskRiteDatabase.From(configuration);
        _currentUser = currentUser;
        _productAccess = productAccess;
        _ticketRepository = ticketRepository;
    }

    public async Task<DeliveryControlResponse> GetAsync(int productId, DeliveryControlRequest request, CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            throw new UnauthorizedAccessException();
        request.Validate();
        if (!await _productAccess.HasAccessAsync(productId, _currentUser.UserId, cancellationToken))
            throw new InvalidOperationException("Product access denied.");
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        var roleName = await RequireDeliveryRoleAsync(connection, transaction, productId, cancellationToken);
        var departmentIds = await ReadDepartmentIdsAsync(connection, transaction, productId, roleName, cancellationToken);
        var policies = await _ticketRepository.GetSlaPoliciesAsync(productId, cancellationToken);
        var departmentNames = await ReadDepartmentNamesAsync(connection, transaction, productId, departmentIds, cancellationToken);
        var followUpsAvailable = await DeliveryFollowupService.AvailableAsync(_configuration, connection, transaction, cancellationToken);
        var response = await DeliveryControlQuery.ExecuteAsync(connection, transaction, productId, _currentUser.UserId,
            departmentIds, policies, request, TurkeyTime.Now, InstallationTimeZone.From(_configuration), departmentNames, cancellationToken, followUpsAvailable);
        await transaction.CommitAsync(cancellationToken);
        return response;
    }

    /// <summary>Returns the user's role name in the product, or refuses when it does not open delivery control.</summary>
    private async Task<string?> RequireDeliveryRoleAsync(DbConnection connection, DbTransaction transaction, int productId, CancellationToken cancellationToken)
    {
        var d = connection.Dialect();
        var accessScope = await connection.QuerySingleOrDefaultAsync<DeliveryAccessScope>(new CommandDefinition($@"
            SELECT{d.Top("1")}
                COALESCE(pr.Name, pu.Role) AS RoleName,
                CAST(CASE WHEN COALESCE(pr.CanManageMembers, 0) = 1 OR COALESCE(pup.Can_Access_Delivery_Control, 0) = 1 THEN 1 ELSE 0 END AS bit) AS CanAccessDeliveryControl
            FROM Product_Users pu
            LEFT JOIN ProductRoles pr ON pr.Id = pu.RoleId
            LEFT JOIN Product_User_Permissions pup ON pup.Product_ID = pu.Product_ID AND pup.User_ID = pu.User_ID
            WHERE pu.Product_ID=@ProductId
              AND pu.User_ID=@UserId
              AND (pu.IS_DELETED=0 OR pu.IS_DELETED IS NULL){d.Limit("1")}",
            new { ProductId = productId, UserId = _currentUser.UserId }, transaction, cancellationToken: cancellationToken));
        if (accessScope is null || !accessScope.CanAccessDeliveryControl
            || !await DeliveryFollowupAccess.CanManageAsync(connection, transaction, productId, _currentUser.UserId, cancellationToken))
            throw new InvalidOperationException("Delivery Control access denied.");
        return accessScope.RoleName;
    }

    // A CTO sees every department of the product, everyone else the departments they belong to.
    private async Task<int[]> ReadDepartmentIdsAsync(DbConnection connection, DbTransaction transaction, int productId, string? roleName, CancellationToken cancellationToken)
    {
        var isCto = string.Equals(ProductRoles.NormalizeOrDefault(roleName), ProductRoles.Cto, StringComparison.OrdinalIgnoreCase);
        var departmentIds = await connection.QueryAsync<int>(new CommandDefinition(isCto
            ? "SELECT ID FROM Departments WHERE Product_ID=@ProductId AND Is_Deleted=0"
            : "SELECT du.Department_ID FROM Department_Users du INNER JOIN Departments d ON d.ID=du.Department_ID WHERE du.User_ID=@UserId AND du.Is_Deleted=0 AND d.Is_Deleted=0 AND d.Product_ID=@ProductId",
            new { ProductId = productId, UserId = _currentUser.UserId }, transaction, cancellationToken: cancellationToken));
        return departmentIds.Distinct().ToArray();
    }

    private static async Task<string[]> ReadDepartmentNamesAsync(DbConnection connection, DbTransaction transaction, int productId, int[] departmentIds, CancellationToken cancellationToken)
    {
        if (departmentIds.Length == 0)
            return [];
        return (await connection.QueryAsync<string>(new CommandDefinition(
            "SELECT Name FROM Departments WHERE Product_ID=@ProductId AND ID IN @Ids ORDER BY Name",
            new { ProductId = productId, Ids = departmentIds }, transaction, cancellationToken: cancellationToken))).ToArray();
    }

    private sealed class DeliveryAccessScope
    {
        public string? RoleName { get; set; }
        public bool CanAccessDeliveryControl { get; set; }
    }
}
