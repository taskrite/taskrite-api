namespace TaskRite.Api.Infrastructure.SupportOperations;

/// <summary>Switch for the support operations feature (assignment, SLA escalation and reply presence).</summary>
public static class SupportOperationsSettings
{
    public const string EnabledKey = "SupportOperations:Enabled";

    public static bool IsEnabled(IConfiguration configuration) => configuration.GetValue<bool>(EnabledKey);
}
