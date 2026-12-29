using TaskRite.Api.Application.Messaging;

namespace TaskRite.Api.Infrastructure.Messaging;

internal static class EmailDeliveryExecution
{
    private const int LastAttempt = 3;

    internal static async Task<bool> BeginAttemptAsync(int attempt, Func<string, Task<bool>> exists, Func<string, Task<bool>> insert)
    {
        if (attempt is < 0 or > LastAttempt)
            throw new MessageDeliveryException(DeliveryOutcome.PermanentFailure);
        if (attempt > 0 && !await WasRejectedAsync(attempt - 1))
            return false;
        if (await insert(AttemptKey(attempt)))
            return true;
        // A rejected message that came back before its retry was queued takes the place of that retry.
        return attempt < LastAttempt && await WasRejectedAsync(attempt) && await insert(AttemptKey(attempt + 1));

        Task<bool> WasRejectedAsync(int rejected) => exists($"email.send.v1:rejected:{rejected}");
        static string AttemptKey(int number) => $"email.send.v1:attempt:{number}";
    }

    // Existing SQL states stay unchanged. "sent" is provider acceptance, never recipient delivery.
    public static async Task TrackAsync(Func<Task> send, Func<Task> accepted, Func<Task> failed)
    {
        var outcome = DeliveryOutcome.Unknown;
        try
        {
            await send();
            outcome = DeliveryOutcome.Accepted;
            await accepted();
        }
        catch (Exception error)
        {
            try
            { await failed(); }
            catch { /* Tracking failure must not erase the send outcome. */ }
            if (outcome != DeliveryOutcome.Accepted && error is MessageDeliveryException)
                throw;
            if (outcome != DeliveryOutcome.Accepted && error is OperationCanceledException)
                throw;
            throw new MessageDeliveryException(DeliveryOutcome.Unknown);
        }
    }

    // Durable marker is written BEFORE any external send, using the existing processed-message table.
    // A crash after the marker may lose a send; it must never silently replay an ambiguous POST.
    public static async Task FencedAsync(Func<Task<bool>> begin, Func<Task> confirmRejection, Func<Task> send)
    {
        if (!await begin())
            throw new MessageDeliveryException(DeliveryOutcome.Unknown);
        try
        { await send(); }
        catch (MessageDeliveryException error) when (error.Outcome == DeliveryOutcome.TransientFailure)
        {
            try
            { await confirmRejection(); }
            catch { throw new MessageDeliveryException(DeliveryOutcome.Unknown); }
            throw;
        }
        catch (MessageDeliveryException) { throw; }
        catch { throw new MessageDeliveryException(DeliveryOutcome.Unknown); }
    }
}
