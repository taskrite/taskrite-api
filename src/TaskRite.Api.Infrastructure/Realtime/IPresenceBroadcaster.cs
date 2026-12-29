namespace TaskRite.Api.Infrastructure.Realtime;

/// <summary>Announces presence changes to the conversations each user belongs to.</summary>
public interface IPresenceBroadcaster
{
    Task PublishAsync(IEnumerable<PresenceChange> changes);
}
