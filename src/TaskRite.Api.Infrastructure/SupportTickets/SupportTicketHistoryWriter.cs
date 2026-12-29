using System.Data.Common;
using Dapper;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.SupportTickets;

internal sealed record SupportTicketHistoryEntry(int TicketId, string ActionType, int ActorUserId, string ActorName, string? ActorDepartment)
{
    public string? FieldChanged { get; init; }
    public string? OldValue { get; init; }
    public string? NewValue { get; init; }
    public string? Notes { get; init; }
}

/// <summary>Appends to the ticket history inside the transaction of the change it describes.</summary>
internal static class SupportTicketHistoryWriter
{
    public static Task InsertAsync(DbConnection connection, DbTransaction transaction, SupportTicketHistoryEntry entry, CancellationToken cancellationToken)
        => connection.ExecuteAsync(new CommandDefinition($@"
            INSERT INTO Support_Ticket_History
                (Ticket_ID, Action_Type, Field_Changed, Old_Value, New_Value,
                 Actor_User_ID, Actor_Name, Actor_Department, Notes, Created_At)
            VALUES
                (@TicketId, @ActionType, @FieldChanged, @OldValue, @NewValue,
                 @ActorUserId, @ActorName, @ActorDepartment, @Notes, {TurkeySqlTime.Now})",
            entry,
            transaction,
            cancellationToken: cancellationToken));
}
