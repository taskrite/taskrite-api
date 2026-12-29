using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TaskRite.Api.Application.Admin;
using TaskRite.Api.Application.Audit;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Calendar;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.Checkout;
using TaskRite.Api.Application.Common.Interfaces;
using TaskRite.Api.Application.CustomerTicketing;
using TaskRite.Api.Application.CustomerTicketing.Attachments;
using TaskRite.Api.Application.Dashboard;
using TaskRite.Api.Application.DeliveryControl;
using TaskRite.Api.Application.Departments;
using TaskRite.Api.Application.ForgotPassword;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Application.Messages;
using TaskRite.Api.Application.Messaging.Dispatching;
using TaskRite.Api.Application.ProductColumns;
using TaskRite.Api.Application.Products;
using TaskRite.Api.Application.ProductUserManagement;
using TaskRite.Api.Application.Security.RateLimiting;
using TaskRite.Api.Application.TimeEntries;
using TaskRite.Api.Application.Todos;
using TaskRite.Api.Application.UserManagement;
using TaskRite.Api.Application.UserProfiles;
using TaskRite.Api.Infrastructure.Admin;
using TaskRite.Api.Infrastructure.Audit;
using TaskRite.Api.Infrastructure.Auth;
using TaskRite.Api.Infrastructure.Authorization;
using TaskRite.Api.Infrastructure.Billing;
using TaskRite.Api.Infrastructure.Calendar;
using TaskRite.Api.Infrastructure.Cdn;
using TaskRite.Api.Infrastructure.Chat;
using TaskRite.Api.Infrastructure.Checkout;
using TaskRite.Api.Infrastructure.Common.Hosting;
using TaskRite.Api.Infrastructure.Common.Workers;
using TaskRite.Api.Infrastructure.CustomerTicketing;
using TaskRite.Api.Infrastructure.Dashboard;
using TaskRite.Api.Infrastructure.DeliveryControl;
using TaskRite.Api.Infrastructure.Departments;
using TaskRite.Api.Infrastructure.ForgotPassword;
using TaskRite.Api.Infrastructure.GitLabIntegrations;
using TaskRite.Api.Infrastructure.Identity;
using TaskRite.Api.Infrastructure.Messages;
using TaskRite.Api.Infrastructure.Messaging;
using TaskRite.Api.Infrastructure.ProductColumns;
using TaskRite.Api.Infrastructure.Products;
using TaskRite.Api.Infrastructure.ProductUserManagement;
using TaskRite.Api.Infrastructure.Security.RateLimiting;
using TaskRite.Api.Infrastructure.SupportOperations;
using TaskRite.Api.Infrastructure.SupportTickets;
using TaskRite.Api.Infrastructure.Tasks;
using TaskRite.Api.Infrastructure.TimeEntries;
using TaskRite.Api.Infrastructure.Todos;
using TaskRite.Api.Infrastructure.UserManagement;
using TaskRite.Api.Infrastructure.UserProfiles;

namespace TaskRite.Api.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddTaskRiteInfrastructureLayer(this IServiceCollection services, IConfiguration configuration)
    {
        ScaleOutPrerequisites.Validate(configuration);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<WorkerReadinessRegistry>();
        services.AddSingleton<IWorkerLeadership, SqlWorkerLeadership>();
        services.AddHostedService<SqlConnectionWarmupService>();
        services.AddHostedService<InstallationAccountAdoption>();
        services.AddHostedService<CalendarReminderBackgroundService>();
        services.AddHostedService<SprintCompletionBackgroundService>();
        services.AddHostedService<TaskDueDateReminderBackgroundService>();

        services.AddScoped<ICurrentUserService, CurrentUserService>();
        services.AddScoped<IProductAccessService, ProductAccessService>();
        services.AddScoped<IWorkItemAccessService, WorkItemAccessService>();
        services.AddScoped<IRateLimitCounterStore, SqlRateLimitCounterStore>();
        services.AddSingleton<IBackgroundWorkerAlertService, LoggingBackgroundWorkerAlertService>();

        services.AddScoped<IAdminMfaSecretProtector, AdminMfaSecretProtector>();
        services.AddScoped<ISystemAdminAuthRepository, SystemAdminAuthRepository>();
        services.AddScoped<IAuditLogRepository, AuditLogRepository>();
        services.AddScoped<IAuditRequestContext, HttpAuditRequestContext>();
        services.AddScoped<IAuthEmailSender, AuthEmailSender>();
        services.AddSingleton(sp => new RefreshTokenFingerprintPolicy(sp.GetRequiredService<IConfiguration>()));
        services.AddScoped<IAuthRepository, AuthRepository>();
        services.AddScoped<IAccountSecurityRepository, AccountSecurityRepository>();
        services.AddSingleton<IAuthSessionValidator, AuthSessionValidator>();
        services.AddScoped<IBillingRepository, BillingRepository>();
        services.AddScoped<IWorkspaceAccountRepository, WorkspaceAccountRepository>();
        services.AddScoped<ICheckoutRepository, CheckoutRepository>();
        services.AddScoped<ITaxIdentifierProtectionService, TaxIdentifierProtectionService>();
        services.AddScoped<ICalendarReminderRepository, CalendarReminderRepository>();
        services.AddScoped<ICalendarRepository, CalendarRepository>();
        services.AddScoped<ICdnRepository, CdnRepository>();
        services.AddScoped<ICdnObjectDeletionQueue, CdnObjectDeletionQueue>();
        services.AddScoped<ICdnStorage, CdnStorage>();
        services.AddSingleton<IPrivateObjectStorage, DeferredR2Storage>();
        services.AddScoped<PrivateStorageRouter>();
        services.AddScoped<ProductLogoStorage>();
        services.AddScoped<IPrivateImageRepository, PrivateImageRepository>();
        services.AddHostedService<CdnUploadRecovery>();
        services.AddHostedService<CdnObjectDeletionWorker>();
        services.AddScoped<ICustomerTicketingRepository, CustomerTicketingRepository>();
        services.AddScoped<ICustomerTicketCustomerRepository, CustomerTicketCustomerRepository>();
        services.AddScoped<ICustomerTicketPortalRepository, CustomerTicketPortalRepository>();
        services.AddScoped<ICustomerTicketAttachmentRepository, CustomerTicketAttachmentRepository>();
        services.AddScoped<IDashboardRepository, DashboardRepository>();
        services.AddScoped<IDepartmentCategoryRepository, DepartmentCategoryRepository>();
        services.AddScoped<IDepartmentMemberRepository, DepartmentMemberRepository>();
        services.AddScoped<IDepartmentRepository, DepartmentRepository>();
        services.AddScoped<IForgotPasswordEmailSender, ForgotPasswordEmailSender>();
        services.AddScoped<IForgotPasswordRepository, ForgotPasswordRepository>();
        services.AddScoped<IGitLabIntegrationAccessRepository, GitLabIntegrationAccessRepository>();
        services.AddScoped<IGitLabTokenProtector, DeferredGitLabTokenProtector>();
        services.AddScoped<IGitLabConnectionStore, GitLabConnectionStore>();
        services.AddScoped<GitLabProjectConnector>();
        services.AddSingleton<GitLabTokenOwner>();
        services.AddScoped<IGitLabBranchClient, GitLabBranchClient>();
        services.AddScoped<IGitLabMergeRequestClient, GitLabMergeRequestClient>();
        services.AddScoped<IGitLabPipelineClient, GitLabPipelineClient>();
        services.AddScoped<IGitLabPermissionRepository, GitLabPermissionRepository>();
        services.AddScoped<IMessageRepository, MessageRepository>();
        var emailPolicy = new EmailProviderPolicy(configuration);
        services.AddSingleton<IEmailProviderPolicy>(emailPolicy);
        if (emailPolicy.Provider == SystemEmailProvider.Smtp)
            services.AddSingleton<IEmailDeliveryService, EmailService>();
        else
        {
            services.AddHttpClient<GraphEmailDeliveryService>(client => client.Timeout = TimeSpan.FromSeconds(30));
            services.AddSingleton<IEmailDeliveryService>(sp => sp.GetRequiredService<GraphEmailDeliveryService>());
        }
        services.AddScoped<IProductColumnRepository, ProductColumnRepository>();
        services.AddScoped<IProductInvitationRepository, ProductInvitationRepository>();
        services.AddScoped<IProductMemberRepository, ProductMemberRepository>();
        services.AddScoped<IProductNotificationService, ProductNotificationService>();
        services.AddScoped<IProductRepository, ProductRepository>();
        services.AddScoped<IProductRoleRepository, ProductRoleRepository>();
        services.AddScoped<IProductUserManagementRepository, ProductUserManagementRepository>();
        services.AddScoped<ITimeEntryRepository, TimeEntryRepository>();
        services.AddScoped<ITodoRepository, TodoRepository>();
        services.AddScoped<IUserManagementEmailSender, UserManagementEmailSender>();
        services.AddScoped<IUserManagementRepository, UserManagementRepository>();
        services.AddScoped<IUserProfileRepository, UserProfileRepository>();
        services.AddScoped<INotificationDeliveryService, NotificationDeliveryService>();
        services.AddScoped<IUserDisplayInfoProvider, UserDisplayInfoProvider>();
        services.AddScoped<IDeliveryControlService, DeliveryControlService>();
        services.AddScoped<DeliveryFollowupService>();
        services.AddHostedService<DeliveryFollowupReconciler>();
        services.AddScoped<ICalendarRealtimeNotifier, CalendarRealtimeNotifier>();
        services.AddScoped<ITodoRealtimeNotifier, TodoRealtimeNotifier>();
        services.AddScoped<IProductColumnRealtimeNotifier, ProductColumnRealtimeNotifier>();
        services.AddScoped<ICdnRealtimeNotifier, CdnRealtimeNotifier>();
        services.AddScoped<ProductCardSummaryService>();

        services.AddSupportTickets();
        services.AddSupportOperations();
        services.AddChat();
        services.AddTasks();

        return services;
    }
}
