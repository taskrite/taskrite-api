using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Admin;
using TaskRite.Api.Application.Audit;
using TaskRite.Api.Application.Auth;
using TaskRite.Api.Application.Billing;
using TaskRite.Api.Application.Calendar;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Application.Checkout;
using TaskRite.Api.Application.CustomerTicketing;
using TaskRite.Api.Application.CustomerTicketing.Attachments;
using TaskRite.Api.Application.Dashboard;
using TaskRite.Api.Application.Departments;
using TaskRite.Api.Application.ForgotPassword;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Application.Messages;
using TaskRite.Api.Application.ProductColumns;
using TaskRite.Api.Application.Products;
using TaskRite.Api.Application.ProductUserManagement;
using TaskRite.Api.Application.Security;
using TaskRite.Api.Application.Security.RateLimiting;
using TaskRite.Api.Application.SupportTickets;
using TaskRite.Api.Application.TimeEntries;
using TaskRite.Api.Application.Todos;
using TaskRite.Api.Application.UserManagement;
using TaskRite.Api.Application.UserProfiles;

namespace TaskRite.Api.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddTaskRiteApplicationLayer(this IServiceCollection services)
    {
        services.AddSingleton(provider => InstallationTimeZone.From(provider.GetRequiredService<IConfiguration>()));
        services.AddScoped<IAdminMfaService, AdminTotpService>();
        services.AddScoped<ISystemAdminAuthService, SystemAdminAuthService>();
        services.AddScoped<IAuditLogService, AuditLogService>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IBillingService, BillingService>();
        services.AddScoped<ICheckoutService, CheckoutService>();
        services.AddScoped<ICalendarService, CalendarService>();
        services.AddScoped<CdnEntityAuthorizer>();
        services.AddScoped<ICdnService, CdnService>();
        services.AddScoped<CustomerTicketOperationsAccess>();
        services.AddScoped<CustomerPortalAccess>();
        services.AddScoped<CustomerTicketEmailNotifier>();
        services.AddScoped<ICustomerTicketingService, CustomerTicketingService>();
        services.AddScoped<ICustomerTicketCustomerService, CustomerTicketCustomerService>();
        services.AddScoped<ICustomerTicketPortalService, CustomerTicketPortalService>();
        services.AddScoped<CustomerTicketAttachmentStore>();
        services.AddScoped<ICustomerTicketAttachmentService, CustomerTicketAttachmentService>();
        services.AddScoped<IDashboardService, DashboardService>();
        services.AddScoped<DepartmentAccessGuard>();
        services.AddScoped<IDepartmentMemberService, DepartmentMemberService>();
        services.AddScoped<IDepartmentService, DepartmentService>();
        services.AddScoped<IForgotPasswordService, ForgotPasswordService>();
        services.AddScoped<IAccountSecurityService, AccountSecurityService>();
        services.AddScoped<IGitLabIntegrationManagementService, GitLabIntegrationManagementService>();
        services.AddScoped<IGitLabMergeRequestService, GitLabMergeRequestService>();
        services.AddScoped<IGitLabPipelineService, GitLabPipelineService>();
        services.AddScoped<IGitLabPermissionService, GitLabPermissionService>();
        services.AddScoped<IMessageService, MessageService>();
        services.AddScoped<IProductColumnService, ProductColumnService>();
        services.AddScoped<IProductInvitationService, ProductInvitationService>();
        services.AddScoped<IProductRoleService, ProductRoleService>();
        services.AddScoped<IProductService, ProductService>();
        services.AddScoped<IProductUserManagementService, ProductUserManagementService>();
        services.AddSingleton<IOutboundDnsResolver, SystemOutboundDnsResolver>();
        services.AddSingleton<IGitLabEgressPolicy, GitLabEgressPolicy>();
        services.AddScoped<ISupportTicketTaskConversionService, SupportTicketTaskConversionService>();
        services.AddScoped<ISupportTicketHistoryService, SupportTicketHistoryService>();
        services.AddScoped<ISupportTicketResponseService, SupportTicketResponseService>();
        services.AddScoped<ISupportTicketInsightService, SupportTicketInsightService>();
        services.AddScoped<ISupportTicketLifecycleService, SupportTicketLifecycleService>();
        services.AddScoped<ISupportTicketUpdateService, SupportTicketUpdateService>();
        services.AddScoped<ISupportTicketCreateService, SupportTicketCreateService>();
        services.AddScoped<ISupportTicketDetailService, SupportTicketDetailService>();
        services.AddScoped<ISupportTicketListService, SupportTicketListService>();
        services.AddScoped<ISupportTicketChatService, SupportTicketChatService>();
        services.AddScoped<ISupportTicketUserDepartmentService, SupportTicketUserDepartmentService>();
        services.AddScoped<ITimeEntryService, TimeEntryService>();
        services.AddScoped<ITodoService, TodoService>();
        services.AddScoped<IUserManagementService, UserManagementService>();
        services.AddScoped<IUserProfileService, UserProfileService>();
        services.AddOptions<DistributedRateLimitOptions>().BindConfiguration(DistributedRateLimitOptions.SectionName);
        services.AddSingleton<IRateLimitClock, SystemRateLimitClock>();
        services.AddScoped<IDistributedRateLimiter, DistributedRateLimiter>();

        return services;
    }
}
