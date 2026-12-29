using Microsoft.Extensions.Configuration;

namespace TaskRite.Api.Infrastructure.Common.Hosting;

// Deployment:MultiInstance=true declares that more than one API instance shares this database.
// Process-local state that would silently diverge across instances is rejected at startup.
// When it holds, RealtimeSingleInstanceLease no longer requires a single instance.
public static class ScaleOutPrerequisites
{
    public const string SettingName = "Deployment:MultiInstance";

    public static bool IsMultiInstance(IConfiguration configuration) => configuration.GetValue(SettingName, false);

    public static IReadOnlyList<string> Problems(IConfiguration configuration)
    {
        if (!IsMultiInstance(configuration))
            return [];
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(configuration["DataProtection:KeyRingPath"]))
            problems.Add("DataProtection:KeyRingPath must point to a key ring shared by every instance.");
        if (!string.Equals(configuration["Storage:Provider"], "R2", StringComparison.OrdinalIgnoreCase))
            problems.Add("Storage:Provider must be R2; Local storage keeps files on a single instance's disk.");
        if (!string.Equals(configuration["Realtime:Backplane"], "Redis", StringComparison.OrdinalIgnoreCase))
            problems.Add("Realtime:Backplane must be Redis; the in-process bus cannot reach other instances.");
        if (configuration.GetValue<bool>("CLOUDFLARE_TURN_ENABLED"))
            problems.Add("Calls (CLOUDFLARE_TURN_ENABLED) must stay off until call state is shared across instances (scale-out phase D).");
        if (configuration["Workers:Leadership:Enabled"] is { } leadership && bool.TryParse(leadership, out var enabled) && !enabled)
            problems.Add("Workers:Leadership:Enabled must not be false; polling workers would run on every instance.");
        return problems;
    }

    public static void Validate(IConfiguration configuration)
    {
        var problems = Problems(configuration);
        if (problems.Count > 0)
            throw new InvalidOperationException($"{SettingName}=true is not supported by this configuration: " + string.Join(" ", problems));
    }
}
