using System.Data.Common;
using Dapper;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Chat;

/// <summary>Reads and saves what the realtime hub needs to know about users: name, availability and conversations.</summary>
public sealed class ChatPresenceStore(IConfiguration configuration)
{
    private readonly TaskRiteDatabase _database = TaskRiteDatabase.From(configuration);

    public async Task<string> GetUsernameAsync(int userId)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand("SELECT Username FROM dbo.Users WHERE ID = @UserId");
        command.AddParameter("@UserId", userId);
        return (await command.ExecuteScalarAsync())?.ToString() ?? string.Empty;
    }

    /// <summary>The availability a user chose; "Online" with version 0 when they never chose one.</summary>
    public async Task<(string Preference, long Version)> GetAvailabilityAsync(int userId)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand(@"
            SELECT Preference, Version FROM dbo.User_Availability_Preferences WHERE UserId = @UserId");
        command.AddParameter("@UserId", userId);
        await using var reader = await command.ExecuteReaderAsync();
        return await reader.ReadAsync() ? (reader.GetString(0), reader.GetInt64(1)) : ("Online", 0);
    }

    /// <summary>Saves the availability and returns its new version.</summary>
    public async Task<long> SaveAvailabilityAsync(int userId, string preference)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync();
        if (await UpdateAsync() is { } version)
            return version;
        try
        {
            await connection.ExecuteAsync("INSERT INTO dbo.User_Availability_Preferences (UserId, Preference, Version) VALUES (@userId, @preference, 1)",
                new { userId, preference });
            return 1;
        }
        catch (DbException error) when (error.IsUniqueViolation())
        {
            // Another device saved the first choice at the same moment.
            return await UpdateAsync() ?? throw new InvalidOperationException("The availability preference disappeared.");
        }

        Task<long?> UpdateAsync() => connection.ExecuteScalarAsync<long?>($@"
            UPDATE dbo.User_Availability_Preferences SET Preference = @preference, Version = Version + 1, UpdatedAt = SYSDATETIMEOFFSET()
            {connection.Dialect().Output("inserted.Version")}
            WHERE UserId = @userId{connection.Dialect().Returning("Version")}", new { userId, preference });
    }

    /// <summary>Active conversations of the user in products they still belong to.</summary>
    public async Task<IReadOnlyList<int>> GetActiveConversationIdsAsync(int userId)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand(@"
                    SELECT DISTINCT g.Id
                    FROM dbo.ChatGroups g
                    INNER JOIN dbo.ChatGroupMembers gm ON gm.GroupId = g.Id AND gm.UserId = @UserId
                    INNER JOIN dbo.Products p ON p.ID = g.ProductId AND p.Deleted_At IS NULL
                    WHERE g.IsActive = 1 AND (
                        EXISTS (SELECT 1 FROM dbo.Product_Users pu WHERE pu.Product_ID = g.ProductId
                            AND pu.User_ID = @UserId AND (pu.IS_DELETED = 0 OR pu.IS_DELETED IS NULL))
                        OR p.Owner_User_ID = @UserId OR p.Manager_User_ID = @UserId)");
        command.AddParameter("@UserId", userId);
        var ids = new List<int>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            ids.Add(reader.GetInt32(0));
        return ids;
    }

    /// <summary>
    /// Everyone in the given conversations with their availability, or null when the caller may not see one of them.
    /// Two set-based reads instead of two queries per conversation. The access rule is the one that applies to joining
    /// a conversation: an active group the caller belongs to, in a product the caller is an eligible member of.
    /// </summary>
    public async Task<IReadOnlyList<(int UserId, string Username, string Preference, long Version)>?> GetMembersAsync(
        int userId, IReadOnlyCollection<int> groupIds, CancellationToken cancellationToken)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        var authorized = (await connection.QueryAsync<int>(new CommandDefinition(@"
                SELECT DISTINCT g.Id
                FROM dbo.ChatGroups g
                INNER JOIN dbo.ChatGroupMembers gm ON gm.GroupId = g.Id AND gm.UserId = @UserId
                INNER JOIN dbo.Products p ON p.ID = g.ProductId
                WHERE g.Id IN @GroupIds AND g.IsActive = 1 AND "
            + ProductMembershipAccess.EligibleMemberPredicate,
            new { UserId = userId, GroupIds = groupIds }, cancellationToken: cancellationToken))).ToHashSet();
        if (userId <= 0 || groupIds.Any(id => !authorized.Contains(id)))
            return null;

        return (await connection.QueryAsync<(int UserId, string Username, string Preference, long Version)>(new CommandDefinition(@"
                SELECT DISTINCT u.ID, u.Username, COALESCE(ap.Preference, 'Online'), COALESCE(ap.Version, CAST(0 AS bigint))
                FROM dbo.ChatGroupMembers gm
                INNER JOIN dbo.Users u ON u.ID = gm.UserId
                INNER JOIN dbo.ChatGroups g ON g.Id = gm.GroupId AND g.IsActive = 1
                LEFT JOIN dbo.User_Availability_Preferences ap ON ap.UserId = u.ID
                WHERE gm.GroupId IN @GroupIds", new { GroupIds = groupIds }, cancellationToken: cancellationToken))).ToList();
    }
}
