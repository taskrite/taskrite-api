using System.Data.Common;
using Dapper;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>Who made a change, with the name and department as they were at that moment.</summary>
internal sealed record TaskActor(int UserId, string Name, string Department);

/// <summary>Writes the audit trail of a task (Task_History).</summary>
internal static class TaskHistoryWriter
{
    public static async Task<TaskActor> GetActorAsync(DbConnection connection, int userId, DbTransaction? transaction = null)
    {
        var d = connection.Dialect();
        var row = await connection.QueryFirstOrDefaultAsync<ActorRow>($@"
            SELECT{d.Top("1")}
                CONCAT(up.Name, CASE WHEN up.Surname IS NOT NULL THEN CONCAT(' ', up.Surname) ELSE '' END) AS ActorName,
                d.Name AS ActorDepartment
            FROM Users u
            LEFT JOIN dbo.User_Profiles up ON up.User_ID = u.ID
            LEFT JOIN Department_Users ud ON ud.User_ID = u.ID AND (ud.IS_DELETED = 0 OR ud.IS_DELETED IS NULL)
            LEFT JOIN Departments d ON d.ID = ud.Department_ID
            WHERE u.ID = @UserId{d.Limit("1")}",
            new { UserId = userId },
            transaction);

        return new TaskActor(userId, row?.ActorName ?? $"User #{userId}", row?.ActorDepartment ?? "");
    }

    public static Task AddFieldChangeAsync(
        DbConnection connection,
        int taskId,
        TaskActor actor,
        TaskFieldChange change,
        DbTransaction transaction)
        => AddAsync(connection, actor, taskId, "Field Updated", change.Field, change.OldValue, change.NewValue, change.Notes, transaction);

    public static Task AddEventAsync(
        DbConnection connection,
        int taskId,
        TaskActor actor,
        string actionType,
        string notes,
        DbTransaction? transaction = null)
        => AddAsync(connection, actor, taskId, actionType, notes: notes, transaction: transaction);

    public static Task AddAsync(
        DbConnection connection,
        TaskActor actor,
        int taskId,
        string actionType,
        string? fieldChanged = null,
        string? oldValue = null,
        string? newValue = null,
        string? notes = null,
        DbTransaction? transaction = null) => connection.ExecuteAsync($@"
            INSERT INTO Task_History
            (Task_ID, Action_Type, Field_Changed, Old_Value, New_Value, Actor_User_ID, Actor_Name, Actor_Department, Notes, Created_At)
            VALUES
            (@TaskId, @ActionType, @FieldChanged, @OldValue, @NewValue, @ActorUserId, @ActorName, @ActorDepartment, @Notes, {TurkeySqlTime.Now})",
            new
            {
                TaskId = taskId,
                ActionType = actionType,
                FieldChanged = fieldChanged,
                OldValue = oldValue,
                NewValue = newValue,
                ActorUserId = actor.UserId,
                ActorName = actor.Name,
                ActorDepartment = actor.Department,
                Notes = notes
            },
            transaction);

    /// <summary>One "Field Updated" row per change; nothing is read or written when there are none.</summary>
    public static async Task AddFieldChangesAsync(
        DbConnection connection, DbTransaction transaction, int taskId, int userId, IReadOnlyList<TaskFieldChange> changes)
    {
        if (changes.Count == 0)
            return;

        var actor = await GetActorAsync(connection, userId, transaction);
        if (string.IsNullOrWhiteSpace(actor.Name))
            actor = actor with { Name = $"User #{userId}" };
        foreach (var change in changes)
            await AddAsync(connection, actor, taskId, "Field Updated", change.Field, change.OldValue, change.NewValue, transaction: transaction);
    }

    private sealed class ActorRow
    {
        public string? ActorName { get; set; }
        public string? ActorDepartment { get; set; }
    }
}
