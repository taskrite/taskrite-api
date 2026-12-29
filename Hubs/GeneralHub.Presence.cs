using Microsoft.AspNetCore.SignalR;

namespace TaskRite.Api.Hubs;

public partial class GeneralHub
{
    public sealed record MyAvailability(string Preference, long Version);

    public async Task<MyAvailability> GetMyAvailability()
    {
        if (UserId <= 0)
            throw new HubException("Invalid session.");
        var (preference, version) = await _presenceStore.GetAvailabilityAsync(UserId);
        return new MyAvailability(preference, version);
    }

    public async Task<MyAvailability> SetAvailabilityPreference(string preference)
    {
        if (UserId <= 0)
            throw new HubException("Invalid session.");
        if (preference is not ("Online" or "Away" or "Busy"))
            throw new HubException("Invalid availability status.");
        var version = await _presenceStore.SaveAvailabilityAsync(UserId, preference);
        var result = new MyAvailability(preference, version);
        var change = _presence.SetPreference(UserId, Username, preference, version);
        if (_cluster != null)
            await _cluster.PublishPreferenceAsync(UserId, Username, preference, version);
        if (change is not null)
            await PublishPresenceAsync(change);
        await Clients.User(UserId.ToString()).SendAsync("AvailabilityPreferenceChanged", result);
        return result;
    }
}
