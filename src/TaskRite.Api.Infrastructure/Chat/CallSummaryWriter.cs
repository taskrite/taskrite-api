using System.Text.Json;
using Dapper;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Infrastructure.Calls;
using TaskRite.Api.Infrastructure.Common.Sql;
using TaskRite.Api.Infrastructure.Realtime;

namespace TaskRite.Api.Infrastructure.Chat;

/// <summary>
/// Writes the end of a group call into its conversation as a server-authored activity message:
/// duration, how many people joined, and what was shared in the chat while the call ran.
/// Clients cannot post this type themselves (<see cref="GroupActivityContent.IsReserved"/>).
/// </summary>
public sealed class CallSummaryWriter(
    IConfiguration configuration,
    IRealtimeNotifier realtime,
    IUserDisplayInfoProvider userDisplay,
    IChatQueryRepository chatQueries,
    ILogger<CallSummaryWriter> logger)
{
    private const int MaxSummaryFiles = 5;
    private const int MaxFileNameLength = 120;

    private readonly TaskRiteDatabase _database = TaskRiteDatabase.From(configuration);

    public async Task WriteAsync(CallSummary summary, CancellationToken cancellationToken)
    {
        await using var connection = _database.CreateConnection();
        await connection.OpenAsync(cancellationToken);
        var group = await connection.QuerySingleOrDefaultAsync<GroupRow>(new CommandDefinition(@"
            SELECT ProductId, IsGroup FROM dbo.ChatGroups WHERE Id = @GroupId AND IsActive = 1",
            new { summary.GroupId }, cancellationToken: cancellationToken));
        if (group is not { IsGroup: true } || group.ProductId != summary.ProductId)
            return;

        // Chat timestamps are stored as Türkiye local time.
        var from = TimeZoneInfo.ConvertTimeFromUtc(summary.StartedAt.UtcDateTime, TurkeyTime.Zone);
        var to = TimeZoneInfo.ConvertTimeFromUtc(summary.EndedAt.UtcDateTime, TurkeyTime.Zone);
        var structuredMessages = await connection.QueryAsync<string>(new CommandDefinition(@"
            SELECT Message FROM dbo.ChatMessages
            WHERE GroupId = @GroupId AND SentAt >= @From AND SentAt <= @To AND DeletedAt IS NULL AND Message LIKE '{%'
            ORDER BY Id", new { summary.GroupId, From = from, To = to }, cancellationToken: cancellationToken));
        var (taskCount, files) = SharedDuringCall(structuredMessages);

        var actor = await userDisplay.GetUserDisplayInfoAsync(summary.StartedBy);
        var content = JsonSerializer.Serialize(new
        {
            type = "group_activity",
            activity = new
            {
                action = "call_ended",
                actorName = string.IsNullOrWhiteSpace(actor.DisplayName) ? "TaskRite" : actor.DisplayName,
                durationSeconds = (int)Math.Max(0, (summary.EndedAt - summary.StartedAt).TotalSeconds),
                participantCount = summary.Participants.Length,
                sharedTaskCount = taskCount,
                sharedFiles = files,
            },
        });
        var timestamp = TurkeyTime.Now;
        var messageId = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            ChatShareMessages.InsertSql(connection.Dialect()) + connection.Dialect().ReturnIdentity(),
            new { summary.GroupId, UserId = summary.StartedBy, Message = content, SentAt = timestamp }, cancellationToken: cancellationToken));

        try
        {
            await realtime.PublishGroupActivityAsync(chatQueries,
                new GroupActivityMessage(messageId, summary.ProductId, summary.GroupId, summary.StartedBy, actor, content, timestamp),
                cancellationToken);
        }
        catch (Exception exception)
        {
            logger.LogWarning("FailureType={FailureType} Group {GroupId} call summary was saved but its realtime notification could not be delivered", FailureCode.Of(exception), summary.GroupId);
        }
    }

    /// <summary>Distinct shared tasks and file names (first few) among the call-time messages.</summary>
    public static (int TaskCount, string[] Files) SharedDuringCall(IEnumerable<string> bodies)
    {
        var taskIds = new HashSet<int>();
        var files = new List<string>();
        foreach (var body in bodies)
        {
            try
            {
                using var document = JsonDocument.Parse(body);
                var message = document.RootElement;
                switch (StringProperty(message, "type"))
                {
                    case "task":
                        if (Property(Property(message, "task"), "taskId") is { ValueKind: JsonValueKind.Number } id && id.TryGetInt32(out var taskId))
                            taskIds.Add(taskId);
                        break;
                    case "cdn_file":
                        if (StringProperty(Property(message, "file"), "originalName") is { Length: > 0 } fileName
                            && files.Count < MaxSummaryFiles && !files.Contains(fileName))
                            files.Add(fileName.Length > MaxFileNameLength ? fileName[..MaxFileNameLength] : fileName);
                        break;
                }
            }
            catch (JsonException) { /* not a structured message after all */ }
        }
        return (taskIds.Count, files.ToArray());
    }

    private static string? StringProperty(JsonElement? element, string name)
        => Property(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    /// <summary>A property of a JSON object by name, ignoring case; null when the element is not an object.</summary>
    private static JsonElement? Property(JsonElement? element, string name)
    {
        if (element is not { ValueKind: JsonValueKind.Object } json)
            return null;
        foreach (var property in json.EnumerateObject())
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                return property.Value;
        return null;
    }

    private sealed class GroupRow
    {
        public int ProductId { get; set; }
        public bool IsGroup { get; set; }
    }
}

/// <summary>Bridges the singleton call registry to the scoped summary writer.</summary>
public sealed class CallSummaryPublisher(IServiceScopeFactory scopes) : ICallSummaryPublisher
{
    public async Task PublishAsync(CallSummary summary, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CallSummaryWriter>().WriteAsync(summary, cancellationToken);
    }
}
