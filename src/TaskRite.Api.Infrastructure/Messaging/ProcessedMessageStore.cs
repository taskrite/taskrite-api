using System.Data.Common;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.Messaging;

public sealed class ProcessedMessageStore
{
    private readonly TaskRiteDatabase _database;

    public ProcessedMessageStore(IConfiguration configuration)
    {
        _database = TaskRiteDatabase.From(configuration);
    }

    public async Task<bool> HasProcessedAsync(Guid messageId, string messageType, CancellationToken cancellationToken)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand("SELECT COUNT(1) FROM Messaging.ProcessedMessages WHERE MessageId = @MessageId AND MessageType = @MessageType");
        command.AddParameter("@MessageId", messageId);
        command.AddParameter("@MessageType", messageType);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken)) > 0;
    }

    internal Task<bool> TryBeginEmailAttemptAsync(Guid messageId, int attempt, CancellationToken cancellationToken)
        => EmailDeliveryExecution.BeginAttemptAsync(attempt,
            type => HasProcessedAsync(messageId, type, cancellationToken),
            type => TryMarkProcessedAsync(messageId, type, cancellationToken));

    internal async Task ConfirmEmailRejectionAsync(Guid messageId, int attempt, CancellationToken cancellationToken)
        => await TryMarkProcessedAsync(messageId, $"email.send.v1:rejected:{attempt}", cancellationToken);

    public async Task<bool> TryMarkProcessedAsync(Guid messageId, string messageType, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = _database.CreateConnection();
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand("INSERT INTO Messaging.ProcessedMessages (MessageId, MessageType, ProcessedAtUtc) VALUES (@MessageId, @MessageType, SYSUTCDATETIME())");
            command.AddParameter("@MessageId", messageId);
            command.AddParameter("@MessageType", messageType);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return true;
        }
        catch (DbException ex) when (ex.IsUniqueViolation())
        {
            return false;
        }
    }
}



