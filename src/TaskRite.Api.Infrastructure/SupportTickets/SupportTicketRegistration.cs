using Microsoft.Extensions.DependencyInjection;
using TaskRite.Api.Application.SupportTickets;

namespace TaskRite.Api.Infrastructure.SupportTickets;

/// <summary>Support tickets: list, detail, replies, history and conversion to tasks.</summary>
internal static class SupportTicketRegistration
{
    public static IServiceCollection AddSupportTickets(this IServiceCollection services)
    {
        services.AddScoped<ISupportTicketTaskConversionRepository, SupportTicketTaskConversionRepository>();
        services.AddScoped<ISupportTicketHistoryRepository, SupportTicketHistoryRepository>();
        services.AddScoped<ISupportTicketResponseRepository, SupportTicketResponseRepository>();
        services.AddScoped<ISupportTicketInsightRepository, SupportTicketInsightRepository>();
        services.AddScoped<ISupportTicketFollowerNotifier, SupportTicketFollowerNotifier>();
        services.AddScoped<ISupportTicketLifecycleRepository, SupportTicketLifecycleRepository>();
        services.AddScoped<ISupportTicketUpdateRepository, SupportTicketUpdateRepository>();
        services.AddScoped<ISupportTicketCreateRepository, SupportTicketCreateRepository>();
        services.AddScoped<ISupportTicketDetailRepository, SupportTicketDetailRepository>();
        services.AddScoped<IInteractiveTicketPermissionsService, InteractiveTicketPermissionsService>();
        services.AddScoped<ISupportTicketListRepository, SupportTicketListRepository>();
        services.AddScoped<ISupportTicketChatRepository, SupportTicketChatRepository>();
        services.AddScoped<ISupportTicketUserDepartmentRepository, SupportTicketUserDepartmentRepository>();
        services.AddScoped<ISupportTicketRealtimeNotifier, SupportTicketRealtimeNotifier>();

        return services;
    }
}
