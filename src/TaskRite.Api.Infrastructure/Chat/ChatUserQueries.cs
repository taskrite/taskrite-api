using System.Data.Common;
using Dapper;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Chat;

/// <summary>User lookups shared by the chat services.</summary>
internal static class ChatUserQueries
{
    /// <summary>SQL for a person's full name, or the username when the profile has none.</summary>
    public static string DisplayNameSql(string user, string profile)
        => $"COALESCE(NULLIF(LTRIM(RTRIM(CONCAT({profile}.Name, ' ', {profile}.Surname))), ''), {user}.Username)";

    /// <summary>A LIKE pattern for texts that contain the search. Use it with ESCAPE '\'; % and _ stay wildcards.</summary>
    public static string ContainsPattern(string search) => $"%{search.Replace("\\", "\\\\")}%";

    public static async Task<int?> FindUserIdAsync(DbConnection connection, string username)
    {
        await using var command = connection.CreateCommand("SELECT ID FROM dbo.Users WHERE Username = @username");
        command.AddParameter("@username", username);
        var userId = await command.ExecuteScalarAsync();
        return userId == null ? null : Convert.ToInt32(userId);
    }

    public static async Task<bool> IsProductUserAsync(TaskRiteDatabase database, int productId, int userId)
    {
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();

        return await IsProductUserAsync(connection, productId, userId);
    }

    public static Task<bool> IsProductUserAsync(DbConnection connection, int productId, int userId, DbTransaction? transaction = null)
        => connection.ExecuteScalarAsync<bool>(@"
            SELECT CAST(CASE WHEN EXISTS (
                SELECT 1
                FROM dbo.Product_Users
                WHERE Product_ID = @productId
                  AND User_ID = @userId
                  AND (IS_DELETED = 0 OR IS_DELETED IS NULL)
            ) THEN 1 ELSE 0 END AS bit)",
            new { productId, userId }, transaction);
}
