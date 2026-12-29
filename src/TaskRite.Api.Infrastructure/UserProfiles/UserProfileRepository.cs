using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.UserProfiles;
using TaskRite.Api.Application.UserProfiles.Models;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Cdn;
using TaskRite.Api.Infrastructure.Common;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.UserProfiles;

public sealed class UserProfileRepository : IUserProfileRepository
{
    private readonly TaskRiteDatabase _database;
    private readonly InstallationTimeZone _timeZone;
    private readonly FileStoragePaths _storagePaths;
    private readonly PrivateStorageRouter? _objects;

    public UserProfileRepository(IConfiguration configuration, IWebHostEnvironment environment, PrivateStorageRouter? objects = null)
    {
        _database = TaskRiteDatabase.From(configuration);
        _timeZone = InstallationTimeZone.From(configuration);
        _storagePaths = new FileStoragePaths(configuration, environment);
        _objects = objects;
    }

    public async Task<UserProfileDto> GetProfileAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        // Guard every product-local projection, including aggregates, at the SQL read boundary.
        var scope = "EXISTS (SELECT 1 FROM dbo.Products p WHERE p.ID=@ProductId AND "
            + ProductMembershipAccess.EligibleMemberPredicate + ")";
        var d = _database.Dialect;
        var profile = await connection.QueryFirstOrDefaultAsync<UserProfileDto>(new CommandDefinition($@"
            SELECT up.Name, up.Surname AS SurName, up.Mail, up.Phone, up.Location,
                up.Description, up.AvatarUrl, pu.Role,
                (SELECT{d.Top("1")}d.Name FROM dbo.Department_Users du
                    JOIN dbo.Departments d ON d.ID=du.Department_ID
                    WHERE du.User_ID=@UserId AND d.Product_ID=@ProductId
                        AND ISNULL(du.Is_Deleted,0)=0 AND ISNULL(d.Is_Deleted,0)=0
                    ORDER BY d.ID{d.Limit("1")}) AS Department,
                CAST(CAST({InstallationSqlTime.FromStored("u.Insert_Datetime", InstallationSqlTime.Literal(_database.Dialect, _timeZone))} AS date) AS varchar(10)) AS Insert_Date
            FROM dbo.User_Profiles up
            JOIN dbo.Users u ON u.ID=up.User_ID AND u.Is_Active=1 AND u.Is_Delete=0
            LEFT JOIN dbo.Product_Users pu ON pu.User_ID=@UserId AND pu.Product_ID=@ProductId
                AND ISNULL(pu.IS_DELETED,0)=0 AND ISNULL(pu.Status,1)=1
            WHERE up.User_ID=@UserId AND " + scope,
            new { ProductId = productId, UserId = userId }, cancellationToken: cancellationToken)) ?? new UserProfileDto();

        var taskStats = await connection.QueryFirstOrDefaultAsync<TaskStatsRow>(new CommandDefinition(@"
            SELECT COUNT(*) AS TotalTasks,
                ISNULL(SUM(CASE WHEN pc.Status='done' THEN 1 ELSE 0 END),0) AS CompletedTasks
            FROM dbo.Tasks t
            LEFT JOIN dbo.ProductColumns pc ON pc.Id=t.ProductColumnId AND pc.ProductId=t.ProductId
            WHERE t.AssigneeId=@UserId AND ISNULL(t.IsDeleted,0)=0 AND t.ProductId=@ProductId AND " + scope,
            new { ProductId = productId, UserId = userId }, cancellationToken: cancellationToken));
        if (taskStats != null)
        {
            profile.TotalTasks = taskStats.TotalTasks;
            profile.CompletedTasks = taskStats.CompletedTasks;
        }

        // This field intentionally lists all currently accessible products, never stale membership rows.
        var products = await connection.QueryAsync<UserProfileProductDto>(new CommandDefinition(@"
            SELECT p.ID AS Id,p.Name,CONCAT(manager.Name,' ',manager.Surname) AS ManagerName
            FROM dbo.Products p LEFT JOIN dbo.User_Profiles manager ON manager.User_ID=p.Manager_User_ID
            WHERE " + ProductMembershipAccess.EligibleMemberPredicate + " ORDER BY p.Name",
            new { UserId = userId }, cancellationToken: cancellationToken));
        profile.Products = products.ToList();

        var today = _timeZone.Now.Date;
        var monthStart = today.AddDays(1 - today.Day);
        profile.HoursLogged = await connection.ExecuteScalarAsync<double>(new CommandDefinition($@"
            SELECT ISNULL(SUM(CAST(t.Hours AS FLOAT)),0) FROM dbo.TimeEntries t
            WHERE t.DeveloperId=@UserId AND ISNULL(t.IsDeleted,0)=0 AND t.ProductId=@ProductId
                AND t.Date>=@MonthStart AND t.Date<@MonthEnd
                AND " + scope,
            new { ProductId = productId, UserId = userId, MonthStart = monthStart, MonthEnd = monthStart.AddMonths(1) }, cancellationToken: cancellationToken));
        profile.ResolvedTickets = await connection.ExecuteScalarAsync<int>(new CommandDefinition($@"
            SELECT COUNT(*) FROM dbo.Support_Tickets_Interactive st
            WHERE st.Assigned_To=@UserId AND ISNULL(st.Is_Deleted,0)=0 AND st.Product_ID=@ProductId
                AND st.Status='resolved'
                AND st.Completed_At>=@MonthStart AND st.Completed_At<@MonthEnd
                AND " + scope,
            new { ProductId = productId, UserId = userId, MonthStart = _timeZone.ToStored(monthStart), MonthEnd = _timeZone.ToStored(monthStart.AddMonths(1)) }, cancellationToken: cancellationToken));
        return profile;
    }

    public async Task<bool> UpdateProfileAsync(int userId, UpdateUserProfileRequest request, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await SqlTextStorage.RequireAsync(connection, null, cancellationToken, new StoredText("dbo.User_Profiles", "Name", request.Name?.Trim(), "Name"),
            new StoredText("dbo.User_Profiles", "Surname", request.SurName?.Trim(), "Surname"), new StoredText("dbo.User_Profiles", "Description", request.Description ?? "", "Description"));
        var affected = await connection.ExecuteAsync(new CommandDefinition(@"
            UPDATE dbo.User_Profiles
            SET Name = @Name,
                Surname = @Surname,
                Description = @Description
            WHERE User_ID = @UserId",
            new
            {
                Name = request.Name?.Trim(),
                Surname = request.SurName?.Trim(),
                Description = request.Description ?? "",
                UserId = userId
            },
            cancellationToken: cancellationToken));

        return affected > 0;
    }

    public async Task<string> SaveAvatarAsync(int userId, string originalFileName, byte[] fileBytes, CancellationToken cancellationToken = default)
    {
        var extension = Path.GetExtension(originalFileName).ToLowerInvariant();
        var uploadsRoot = _storagePaths.AvatarRoot;
        Directory.CreateDirectory(uploadsRoot);

        var fileName = $"user-{userId}-{Guid.NewGuid():N}{extension}";
        var fullPath = FileStoragePaths.Resolve(uploadsRoot, fileName);

        // Keep the logical legacy URL stable; the remote reference remains in private SQL metadata.
        string? objectReference = null;
        if (_objects != null)
            objectReference = await _objects.SaveAsync("avatars", fileName, (stream, token) => stream.WriteAsync(fileBytes, token).AsTask(),
            PrivateImageData.MimeForName(fileName), 10 * 1024 * 1024, cancellationToken);
        else
            await FileStoragePaths.WriteNewAsync(fullPath, (stream, token) => stream.WriteAsync(fileBytes, token).AsTask(), cancellationToken);

        var avatarUrl = $"/uploads/avatars/{fileName}";
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken);
        var commitStarted = false;
        try
        {
            var affected = await connection.ExecuteAsync(new CommandDefinition("UPDATE dbo.User_Profiles SET AvatarUrl=@avatarUrl WHERE User_ID=@userId", new { avatarUrl, userId }, tx, cancellationToken: cancellationToken));
            if (affected == 0)
                throw new InvalidOperationException("User profile not found.");
            if (objectReference?.StartsWith("r2:", StringComparison.Ordinal) == true)
                await connection.ExecuteAsync(new CommandDefinition("INSERT INTO dbo.PrivateAvatarObjects(PublicPath,UserId,StorageReference) VALUES(@avatarUrl,@userId,@objectReference)", new { avatarUrl, userId, objectReference }, tx, cancellationToken: cancellationToken));
            commitStarted = true;
            await tx.CommitAsync(CancellationToken.None);
        }
        catch
        {
            if (!commitStarted)
            {
                await tx.RollbackAsync(CancellationToken.None);
                if (_objects != null && objectReference != null)
                    await _objects.DeleteAsync("avatars", objectReference, CancellationToken.None);
                else if (File.Exists(fullPath))
                    File.Delete(fullPath);
            }
            throw;
        }
        return avatarUrl;
    }

    public async Task DeleteAvatarAsync(int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.ExecuteAsync(new CommandDefinition(@"
            UPDATE dbo.User_Profiles
            SET AvatarUrl = NULL
            WHERE User_ID = @UserId",
            new { UserId = userId },
            cancellationToken: cancellationToken));
    }

    private sealed class TaskStatsRow
    {
        public int TotalTasks { get; set; }
        public int CompletedTasks { get; set; }
    }
}




