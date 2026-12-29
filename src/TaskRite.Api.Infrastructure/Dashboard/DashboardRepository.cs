using System.Data.Common;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Dashboard;
using TaskRite.Api.Application.Dashboard.Models;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Dashboard;

public sealed class DashboardRepository : IDashboardRepository
{
    private readonly TaskRiteDatabase _database;
    private readonly InstallationTimeZone _timeZone;

    public DashboardRepository(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
        _timeZone = InstallationTimeZone.From(configuration);
    }

    public async Task<DashboardAccessSnapshot> GetAccessSnapshotAsync(int productId, int userId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        return await DashboardAccessReader.ReadAsync(connection, productId, userId, cancellationToken);
    }

    public async Task<DashboardStatsDto> GetScopedStatsAsync(int productId, int userId, DashboardQuery query, DashboardAccessSnapshot access, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        return await DashboardStatsReader.ReadAsync(connection, productId, userId, query, access, _timeZone, cancellationToken);
    }

    public async Task<DashboardLayoutDto?> GetUserLayoutAsync(int productId, int userId, string categoryCode, CancellationToken cancellationToken = default)
    {
        await using var conn = _database.CreateConnection();
        await conn.OpenAsync(cancellationToken);
        var dialect = conn.Dialect();
        await using var cmd = conn.CreateCommand($@"
            SELECT {dialect.Top("1")} Layout_Json, Version, Department_Category_Code
            FROM dbo.User_Dashboard_Layouts
            WHERE Product_ID = @ProductId
              AND User_ID = @UserId
            ORDER BY CASE WHEN Department_Category_Code=@CategoryCode THEN 0 ELSE 1 END, Updated_At DESC, Department_Category_Code{dialect.Limit("1")}");
        cmd.AddParameter("@ProductId", productId);
        cmd.AddParameter("@UserId", userId);
        cmd.AddParameter("@CategoryCode", categoryCode);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            return null;

        var raw = reader.GetString(0);
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        DashboardLayoutDto? layout;
        try
        {
            layout = JsonSerializer.Deserialize<DashboardLayoutDto>(raw, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException)
        {
            return null;
        }

        if (layout != null)
        {
            layout.IsInherited = !string.Equals(reader.GetString(2), categoryCode, StringComparison.OrdinalIgnoreCase);
            // An inherited layout has no row in this category; CAS must create version 1 from zero.
            layout.Version = layout.IsInherited ? 0 : reader.GetInt32(1);
        }
        return layout;
    }

    public async Task SaveUserLayoutAsync(int productId, int userId, string categoryCode, DashboardLayoutDto layout, CancellationToken cancellationToken = default)
    {
        layout.IsInherited = false;
        await using var conn = _database.CreateConnection();
        await conn.OpenAsync(cancellationToken);
        // The first version is a new row, which the unique index admits once; every later one replaces the version it was made from.
        await using var write = conn.CreateCommand(layout.Version == 0
            ? @"INSERT INTO dbo.User_Dashboard_Layouts(Product_ID,User_ID,Department_Category_Code,Layout_Json,Version,Created_At,Updated_At)
                VALUES(@ProductId,@UserId,@CategoryCode,@Json,@Version,SYSUTCDATETIME(),SYSUTCDATETIME())"
            : @"UPDATE dbo.User_Dashboard_Layouts SET Layout_Json=@Json,Version=@Version,Updated_At=SYSUTCDATETIME()
                WHERE Product_ID=@ProductId AND User_ID=@UserId AND Department_Category_Code=@CategoryCode AND Version=@Version-1");
        layout.Version++;
        write.AddParameter("@ProductId", productId);
        write.AddParameter("@UserId", userId);
        write.AddParameter("@CategoryCode", categoryCode);
        write.AddParameter("@Version", layout.Version);
        write.AddParameter("@Json", JsonSerializer.Serialize(layout));
        try
        {
            if (await write.ExecuteNonQueryAsync(cancellationToken) == 1)
                return;
        }
        catch (DbException exception) when (exception.IsUniqueViolation())
        {
        }
        layout.Version--;
        throw new DashboardLayoutConflictException();
    }
}
