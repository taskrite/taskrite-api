namespace TaskRite.Api.Infrastructure.SupportOperations;

/// <summary>Ticket assignment, SLA escalation and the worker that runs it.</summary>
internal static class SupportOperationsRegistration
{
    public static IServiceCollection AddSupportOperations(this IServiceCollection services)
    {
        services.AddSingleton<SupportOperationsDatabase>();
        services.AddSingleton<SupportReplyPresenceStore>();
        services.AddScoped<SupportOperationsStore>();
        services.AddScoped<SupportEscalations>();
        services.AddHostedService<SupportOperationsWorker>();

        return services;
    }
}
