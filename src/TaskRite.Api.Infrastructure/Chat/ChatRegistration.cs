using Microsoft.Extensions.DependencyInjection;
using TaskRite.Api.Application.Chat;
using TaskRite.Api.Infrastructure.Calls;

namespace TaskRite.Api.Infrastructure.Chat;

/// <summary>Chat services and the call summary written into a conversation.</summary>
internal static class ChatRegistration
{
    public static IServiceCollection AddChat(this IServiceCollection services)
    {
        services.AddScoped<IChatMutationRepository, ChatMutationRepository>();
        services.AddScoped<IChatQueryRepository, ChatQueryRepository>();
        services.AddScoped<IChatReactionRepository, ChatReactionRepository>();
        services.AddScoped<IChatPollRepository, ChatPollRepository>();
        services.AddScoped<IChatConversationService, ChatConversationService>();
        services.AddScoped<IChatConversationPreferenceService, ChatConversationPreferenceService>();
        services.AddScoped<IChatGroupService, ChatGroupService>();
        services.AddScoped<IChatGroupActivityService, ChatGroupActivityService>();
        services.AddScoped<IChatMessageService, ChatMessageService>();
        services.AddScoped<IChatMessageSender, ChatMessageSender>();
        services.AddScoped<IChatMessagePinService, ChatMessagePinService>();
        services.AddScoped<IChatMessageSearchService, ChatMessageSearchService>();
        services.AddScoped<IChatReactionService, ChatReactionService>();
        services.AddScoped<IChatPollService, ChatPollService>();
        services.AddScoped<IChatTaskShareService, ChatTaskShareService>();
        services.AddScoped<IChatSupportTicketShareService, ChatSupportTicketShareService>();
        services.AddScoped<CallSummaryWriter>();
        services.AddSingleton<ICallSummaryPublisher, CallSummaryPublisher>();

        return services;
    }
}
