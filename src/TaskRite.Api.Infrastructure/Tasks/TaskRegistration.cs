using Microsoft.Extensions.DependencyInjection;
using TaskRite.Api.Application.Tasks;

namespace TaskRite.Api.Infrastructure.Tasks;

/// <summary>Tasks, sprints and task branches.</summary>
internal static class TaskRegistration
{
    public static IServiceCollection AddTasks(this IServiceCollection services)
    {
        services.AddScoped<ITaskEffectivePermissionsService, TaskEffectivePermissionsService>();
        services.AddScoped<ITaskCommandService, TaskCommandService>();
        services.AddScoped<ITaskDevelopmentService, TaskDevelopmentService>();
        services.AddScoped<ITaskBranchWorkflow, TaskBranchWorkflow>();
        services.AddScoped<ITaskBranchRecovery, TaskBranchRecovery>();
        services.AddScoped<ITaskBranchRemote, GitLabTaskBranchRemote>();
        services.AddScoped<ITaskCommentService, TaskCommentService>();
        services.AddScoped<ITaskNoteService, TaskNoteService>();
        services.AddScoped<ITaskSubTaskService, TaskSubTaskService>();
        services.AddScoped<ITaskHistoryService, TaskHistoryService>();
        services.AddScoped<ITaskMetadataService, TaskMetadataService>();
        services.AddScoped<ITaskSprintQueryService, TaskSprintQueryService>();
        services.AddScoped<ITaskSprintCommandService, TaskSprintCommandService>();
        services.AddScoped<TaskSprintAnalyticsService>();
        services.AddHostedService<SprintAnalyticsWorker>();
        services.AddHostedService<SprintEventOutboxWorker>();
        services.AddScoped<ITaskDetailQueryService, TaskDetailQueryService>();
        services.AddScoped<ITaskListQueryService, TaskListQueryService>();
        services.AddScoped<ITaskSprintAssignmentService, TaskSprintAssignmentService>();
        services.AddScoped<ITaskFieldMutationService, TaskFieldMutationService>();
        services.AddScoped<ITaskPlanningService, TaskPlanningService>();
        services.AddScoped<ITaskLinkService, TaskLinkService>();
        services.AddScoped<ITaskWatcherService, TaskWatcherService>();
        services.AddScoped<ITaskSavedViewService, TaskSavedViewService>();
        services.AddScoped<ITaskOrderingService, TaskOrderingService>();
        services.AddScoped<ITaskAttachmentService, TaskAttachmentService>();

        return services;
    }
}
