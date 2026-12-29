using Dapper;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Tasks;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

public sealed class TaskMetadataService : ITaskMetadataService
{
    private readonly TaskRiteDatabase _database;
    private readonly ILogger<TaskMetadataService> _logger;

    public TaskMetadataService(IConfiguration configuration, ILogger<TaskMetadataService> logger)
    {
        _database = TaskRiteDatabase.From(configuration);
        _logger = logger;
    }

    public async Task<OperationResult<TaskAssignableResponseResult>> GetAssignableAssigneesAsync(int productId, int userId)
    {
        if (productId <= 0)
        {
            return OperationResult<TaskAssignableResponseResult>.Validation("ProductId is required");
        }

        if (userId == 0)
        {
            return OperationResult<TaskAssignableResponseResult>.Unauthorized("Invalid token");
        }

        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync();

            if (!await TaskAccessPolicy.HasProductAccessAsync(connection, productId, userId))
            {
                return OperationResult<TaskAssignableResponseResult>.Forbidden("You do not have access to the assignee list of this product");
            }

            var parameters = new DynamicParameters();
            parameters.Add("ProductId", productId);

            var users = (await connection.QueryAsync<TaskAssignableUserResult>(@"
                SELECT DISTINCT
                    u.ID AS UserId,
                    p.ID AS PrincipalId,
                    COALESCE(
                        NULLIF(" + TaskSqlFragments.UserFullName + @", ''),
                        NULLIF(p.Display_Name, ''),
                        NULLIF(u.Username, ''),
                        u.Mail
                    ) AS Name,
                    u.Username,
                    up.AvatarUrl AS AvatarUrl,
                    up.AvatarUrl AS ProfileImageUrl,
                    pu.Role
                FROM Product_Users pu
                INNER JOIN Users u
                    ON u.ID = pu.User_ID
                INNER JOIN Principals p
                    ON p.User_ID = u.ID
                   AND p.Principal_Type = 'USER'
                LEFT JOIN dbo.User_Profiles up
                    ON up.User_ID = u.ID
                WHERE pu.Product_ID = @ProductId
                  AND (pu.IS_DELETED = 0 OR pu.IS_DELETED IS NULL)
                  AND u.Is_Delete = 0
                  AND u.Is_Active = 1
                  AND UPPER(LTRIM(RTRIM(ISNULL(pu.Role, '')))) <> 'OTHER'
                ORDER BY Name", parameters)).ToList();

            return OperationResult<TaskAssignableResponseResult>.Success(new TaskAssignableResponseResult
            {
                Users = users
            });
        }
        catch (Exception ex)
        {
            _logger.LogError("FailureType={FailureType} Failed to load task assignable assignees for product {ProductId}", FailureCode.Of(ex), productId);
            return OperationResult<TaskAssignableResponseResult>.Unexpected($"Could not load assignees: {FailureCode.Of(ex)}");
        }
    }
}
