using System.Text.Json;
using TaskRite.Api.Application.Common;

namespace TaskRite.Api.Hubs;

/// <summary>
/// Tells the other instances what this one sent or revoked. Local delivery already happened, so a bus failure
/// only means that peers miss the event.
/// </summary>
internal sealed class RealtimeIntentPublisher(IRealtimeBus? bus, string instanceId, JsonSerializerOptions json, ILogger logger)
{
    private bool HasPeers => bus != null && bus.HasPeers(instanceId);

    public Task PublishSendAsync(
        string kind, IReadOnlyList<string>? targets, IReadOnlyList<string>? except, RealtimeMessage message, CancellationToken cancellationToken)
    {
        if (!HasPeers)
            return Task.CompletedTask;
        string argsJson;
        string?[] argTypes;
        try
        {
            (argsJson, argTypes) = RealtimeArgsCodec.Encode(message.Args, json);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Realtime intent not published: payload not serializable. Method={Method} FailureType={FailureType}",
                message.Method, FailureCode.Of(ex));
            return Task.CompletedTask;
        }
        return PublishAsync(new RealtimeEnvelope(RealtimeEnvelope.CurrentVersion, instanceId, kind, targets, except,
            message.Method, argsJson, argTypes, message.Product), cancellationToken);
    }

    public async Task PublishAsync(RealtimeEnvelope envelope, CancellationToken cancellationToken = default)
    {
        if (!HasPeers)
            return;
        try
        {
            await bus!.PublishAsync(envelope, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Realtime intent publish failed. Kind={Kind} FailureType={FailureType}", envelope.Kind, FailureCode.Of(ex));
        }
    }
}
