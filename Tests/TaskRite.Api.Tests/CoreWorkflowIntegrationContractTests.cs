using Xunit;

namespace TaskRite.Api.Tests;

public sealed class CoreWorkflowIntegrationContractTests
{
    private static readonly string RepositoryRoot = LocateRepositoryRoot();

    [Fact]
    public void TaskWorkflow_HasEndpointServiceRegistrationAndProductScopedPersistence()
    {
        var controller = ReadSource("Controllers", "TasksController.cs");
        var listQueryService = ReadSource("src", "TaskRite.Api.Infrastructure", "Tasks", "TaskListQueryService.cs");
        var taskRegistration = ReadSource("src", "TaskRite.Api.Infrastructure", "Tasks", "TaskRegistration.cs");

        AssertContainsAll(
            controller,
            "[Route(\"api/[controller]\")]",
            "[HttpGet]",
            "[HttpPost]",
            "ITaskCommandService",
            "_taskCommandService.CreateTaskAsync(request",
            "ITaskDevelopmentService",
            "_taskDevelopmentService.GetGitCommitsAsync",
            "_taskDevelopmentService.CreateBranchAsync",
            "ITaskListQueryService",
            "_taskListQueryService.GetTasksAsync(productId",
            "_taskSprintQueryService.GetSprintsAsync(productId");

        AssertContainsAll(
            ReadSource("src", "TaskRite.Api.Infrastructure", "Tasks", "TaskCommandService.cs"),
            "HasProductAccessAsync(connection, request.ProductId, userId)",
            "ProductColumns");

        AssertContainsAll(
            listQueryService,
            "HasProductAccessAsync(connection, productId, userId)",
            "TaskSprintLookup.GetActiveSprintIdAsync(connection, productId)",
            "WHERE t.ProductId = @ProductId",
            "TaskSprintAssignments");

        Assert.DoesNotContain("ITasksService", taskRegistration);
        Assert.DoesNotContain("TasksService", taskRegistration);
        Assert.Contains("services.AddScoped<ITaskCommandService, TaskCommandService>();", taskRegistration);
        Assert.Contains("services.AddScoped<ITaskDevelopmentService, TaskDevelopmentService>();", taskRegistration);
        Assert.Contains("services.AddScoped<ITaskListQueryService, TaskListQueryService>();", taskRegistration);
    }

    [Fact]
    public void BillingWorkflow_IsAccountScopedAndHasPlanChangeEndpoints()
    {
        var controller = ReadSource("Controllers", "BillingController.cs");
        var service = ReadSource("src", "TaskRite.Api.Application", "Billing", "BillingService.cs");
        var repository = ReadSource("src", "TaskRite.Api.Infrastructure", "Billing", "BillingRepository.cs");
        var dependencyInjection = ReadSource("src", "TaskRite.Api.Infrastructure", "DependencyInjection.cs");

        AssertContainsAll(
            controller,
            "[Route(\"api/[controller]\")]",
            "IBillingService",
            "[HttpPost(\"change-plan\")]",
            "[HttpPost(\"payment-callback\")]",
            "[HttpGet(\"current\")]");

        AssertContainsAll(
            service,
            "GetAccountIdForUserAsync(_currentUser.UserId",
            "IsAccountBillingAdminAsync(accountId.Value, _currentUser.UserId",
            "CheckAccountLimitAsync(accountId.Value",
            "GetAccountIdForProductAsync(productId");

        AssertContainsAll(
            repository,
            "AccountUsers",
            "Subscriptions",
            "PlanFeatures",
            "WHERE s.AccountId = @AccountId",
            "AccountBillingOwnership.CanManageAsync(connection, accountId, userId",
            "\"MaxProducts\" => \"SELECT COUNT(1) FROM dbo.Products WHERE AccountId = @AccountId AND Deleted_At IS NULL\"",
            "\"MaxUsers\" => \"SELECT COUNT(1) FROM dbo.AccountUsers WHERE AccountId = @AccountId AND IsDeleted = 0\"");

        AssertContainsAll(
            ReadSource("src", "TaskRite.Api.Infrastructure", "Billing", "AccountBillingOwnership.cs"),
            "a.Id=@AccountId AND a.OwnerUserId=@UserId",
            "au.UserId=@UserId AND au.IsDeleted=0");

        Assert.Contains("services.AddScoped<IBillingRepository, BillingRepository>();", dependencyInjection);
    }

    [Fact]
    public void InviteWorkflow_LinksProductInvitationToBillingNotificationsAndTokenAccept()
    {
        var controller = ReadSource("Controllers", "ProductsController.cs");
        var service = ReadSource("src", "TaskRite.Api.Application", "Products", "ProductInvitationService.cs");
        var repository = ReadSource("src", "TaskRite.Api.Infrastructure", "Products", "ProductInvitationRepository.cs")
            + ReadSource("src", "TaskRite.Api.Infrastructure", "Products", "ProductInvitationRepository.Acceptance.cs");
        var notifications = ReadSource("src", "TaskRite.Api.Infrastructure", "Products", "ProductNotificationService.cs");

        AssertContainsAll(
            controller,
            "IProductService",
            "IProductInvitationService",
            "[HttpGet(\"{id:int}/invitations\")]",
            "[HttpPost(\"invitations\")]",
            "[HttpGet(\"invitations/lookup\")]",
            "[HttpPost(\"invitations/accept-by-token\")]",
            "[HttpPut(\"invitations/{id:int}/accept\")]",
            "[HttpPut(\"invitations/{id:int}/reject\")]");

        AssertContainsAll(
            service,
            "CreateInvitationAsync",
            "AcceptInvitationByTokenAsync",
            "AcceptInvitationAsync",
            "RejectInvitationAsync",
            "CheckProductAccountLimitAsync(productId, \"MaxUsers\"",
            "CheckSelfHostedSeatLimitAsync(dto.product_id",
            "CheckSelfHostedSeatLimitAsync(invitation.ProductId",
            "SendInvitationEmailAsync");
        AssertContainsAll(repository, "AccountQuotaTransaction.LockAsync", "AccountQuotaTransaction.AdmitMemberAsync", "transaction.CommitAsync");
        var quota = ReadSource("src", "TaskRite.Api.Infrastructure", "Billing", "AccountQuotaTransaction.cs");
        AssertContainsAll(quota, "transaction.LockAsync($\"TaskRite:AccountQuota:{accountId}\"", "COUNT(DISTINCT UserId)", "INSERT INTO dbo.AccountUsers");

        AssertContainsAll(
            repository,
            "Product_Invitations",
            "Invite_Token",
            "Token_Expiry",
            "WHERE i.Product_ID = @ProductId",
            "WHERE pi.Invite_Token = @Token",
            "INSERT INTO dbo.Product_Users");

        AssertContainsAll(
            notifications,
            "SendInvitationNotificationAsync",
            "SendInvitationEmailAsync",
            "SendMemberAddedEmailAsync",
            "BuildInvitationBody");
    }

    [Fact]
    public void SupportTicketWorkflow_HasDepartmentScopedEndpointsAndConversionChain()
    {
        var controller = ReadSource("Controllers", "SupportTicketsController.cs");
        var createRepository = ReadSource("src", "TaskRite.Api.Infrastructure", "SupportTickets", "SupportTicketCreateRepository.cs");
        var listRepository = ReadSource("src", "TaskRite.Api.Infrastructure", "SupportTickets", "SupportTicketListRepository.cs");
        var conversionRepository = ReadSource("src", "TaskRite.Api.Infrastructure", "SupportTickets", "SupportTicketTaskConversionRepository.cs");
        var applicationRegistration = ReadSource("src", "TaskRite.Api.Application", "DependencyInjection.cs");

        AssertContainsAll(
            controller,
            "[Route(\"api/products/{productId}/tickets\")]",
            "GuardTicketAccessAsync",
            "GetSupportTicketProductIdAsync(ticketId)",
            "[HttpGet(\"from-department\")]",
            "[HttpGet(\"to-department\")]",
            "[HttpPost(\"{ticketId}/convert-to-task\")]",
            "[HttpPost(\"{ticketId}/responses\")]",
            "[HttpGet(\"{ticketId}/history\")]");

        AssertContainsAll(
            createRepository,
            "IsDepartmentInProductAsync",
            "Product_ID = @ProductId",
            "To_Department",
            "From_Department");

        AssertContainsAll(
            listRepository,
            "Product_ID = @ProductId",
            "FromDepartment",
            "ToDepartment",
            "FromDepartments",
            "ToDepartments");

        AssertContainsAll(
            conversionRepository,
            "CanAccessTicketAsync",
            "AND st.Product_ID = @ProductId",
            "WHERE ID = @TicketId AND Product_ID = @ProductId",
            "INSERT INTO Tasks",
            "SupportTicketTaskLinks");

        AssertContainsAll(
            applicationRegistration,
            "services.AddScoped<ISupportTicketCreateService, SupportTicketCreateService>();",
            "services.AddScoped<ISupportTicketListService, SupportTicketListService>();",
            "services.AddScoped<ISupportTicketTaskConversionService, SupportTicketTaskConversionService>();",
            "services.AddScoped<ISupportTicketResponseService, SupportTicketResponseService>();",
            "services.AddScoped<ISupportTicketHistoryService, SupportTicketHistoryService>();");
    }

    [Fact]
    public void CustomerPortalWorkflow_HasInternalProductGuardAndPublicAccessKeyIsolation()
    {
        var controller = ReadSource("Controllers", "CustomerTicketingController.cs")
            + ReadSource("Controllers", "CustomerTicketPortalController.cs");
        var service = ReadSource("src", "TaskRite.Api.Application", "CustomerTicketing", "CustomerTicketingService.cs")
            + ReadSource("src", "TaskRite.Api.Application", "CustomerTicketing", "CustomerTicketCustomerService.cs")
            + ReadSource("src", "TaskRite.Api.Application", "CustomerTicketing", "CustomerTicketOperationsAccess.cs")
            + ReadSource("src", "TaskRite.Api.Application", "CustomerTicketing", "CustomerPortalAccess.cs")
            + ReadSource("src", "TaskRite.Api.Application", "CustomerTicketing", "CustomerTicketPortalService.cs");
        var repository = ReadSource("src", "TaskRite.Api.Infrastructure", "CustomerTicketing", "CustomerTicketingRepository.cs")
            + ReadSource("src", "TaskRite.Api.Infrastructure", "CustomerTicketing", "CustomerTicketCustomerRepository.cs")
            + ReadSource("src", "TaskRite.Api.Infrastructure", "CustomerTicketing", "CustomerTicketPortalRepository.cs")
            + ReadSource("src", "TaskRite.Api.Infrastructure", "CustomerTicketing", "CustomerTicketingSql.cs");
        var applicationDependencyInjection = ReadSource("src", "TaskRite.Api.Application", "DependencyInjection.cs");
        var dependencyInjection = ReadSource("src", "TaskRite.Api.Infrastructure", "DependencyInjection.cs");

        AssertContainsAll(
            controller,
            "[Route(\"api/products/{productId:int}/customer-ticketing\")]",
            "[Route(\"api/customer-ticket-portal/{accessKey}\")]",
            "portal-link",
            "tickets/{ticketId:int}/messages",
            "GetPortalSession",
            "CreateTicket");

        AssertContainsAll(
            service,
            "EnsureProductAccessAsync(productId",
            "_productAccess.HasAccessAsync(productId, _currentUser.UserId",
            "CustomerPortalAccessKey.Create()",
            "CustomerPortalAccessKey.Hash(accessKey)",
            "GetPortalSessionAsync(string accessKey",
            "CreateTicketAsync(string accessKey",
            "SendMessageAsync(string accessKey");

        AssertContainsAll(
            repository,
            "AccessKeyHash",
            "WHERE c.AccessKeyHash = @AccessKeyHash",
            "WHERE c.ProductId = @ProductId",
            "WHERE t.ProductId = @ProductId",
            "CustomerTicketMessages",
            "CustomerTickets");

        AssertContainsAll(
            dependencyInjection,
            "services.AddScoped<ICustomerTicketingRepository, CustomerTicketingRepository>();",
            "services.AddScoped<ICustomerTicketCustomerRepository, CustomerTicketCustomerRepository>();",
            "services.AddScoped<ICustomerTicketPortalRepository, CustomerTicketPortalRepository>();");

        AssertContainsAll(
            applicationDependencyInjection,
            "services.AddScoped<ICustomerTicketingService, CustomerTicketingService>();",
            "services.AddScoped<ICustomerTicketCustomerService, CustomerTicketCustomerService>();",
            "services.AddScoped<ICustomerTicketPortalService, CustomerTicketPortalService>();");
    }

    [Fact]
    public void GitLabWorkflow_RequiresProductAccessAndConfigScopedOperations()
    {
        var controller = ReadSource("Controllers", "GitLabIntegrationsController.cs");
        var managementService = ReadSource("src", "TaskRite.Api.Application", "GitLabIntegrations", "GitLabIntegrationManagementService.cs");
        var mergeRequestService = ReadSource("src", "TaskRite.Api.Application", "GitLabIntegrations", "GitLabMergeRequestService.cs");
        var pipelineService = ReadSource("src", "TaskRite.Api.Application", "GitLabIntegrations", "GitLabPipelineService.cs");
        var connectionStore = ReadSource("src", "TaskRite.Api.Infrastructure", "GitLabIntegrations", "GitLabConnectionStore.cs");
        var projectConnector = ReadSource("src", "TaskRite.Api.Infrastructure", "GitLabIntegrations", "GitLabProjectConnector.cs");
        var branchClient = ReadSource("src", "TaskRite.Api.Infrastructure", "GitLabIntegrations", "GitLabBranchClient.cs");
        var mergeRequestClient = ReadSource("src", "TaskRite.Api.Infrastructure", "GitLabIntegrations", "GitLabMergeRequestClient.cs");
        var accessRepository = ReadSource("src", "TaskRite.Api.Infrastructure", "GitLabIntegrations", "GitLabIntegrationAccessRepository.cs");
        var permissionService = ReadSource("src", "TaskRite.Api.Application", "GitLabIntegrations", "GitLabPermissionService.cs");
        var permissionRepository = ReadSource("src", "TaskRite.Api.Infrastructure", "GitLabIntegrations", "GitLabPermissionRepository.cs");
        var applicationDependencyInjection = ReadSource("src", "TaskRite.Api.Application", "DependencyInjection.cs");
        var dependencyInjection = ReadSource("src", "TaskRite.Api.Infrastructure", "DependencyInjection.cs");

        AssertContainsAll(
            controller,
            "[Route(\"api/products/{productId}/gitlab\")]",
            "[HttpGet(\"config\")]",
            "[HttpPut(\"config\")]",
            "[HttpDelete(\"config/{configId:int}\")]",
            "[HttpGet(\"commit-diff\")]",
            "[HttpGet(\"merge-requests\")]",
            "[HttpGet(\"branches/{configId:int}\")]",
            "[HttpPost(\"merge-requests/{configId:int}/{mergeRequestIid:int}/approve\")]",
            "[HttpPost(\"merge-requests/{configId:int}/{mergeRequestIid:int}/reject\")]",
            "[HttpPost(\"merge-requests/{configId:int}/{mergeRequestIid:int}/merge\")]",
            "[HttpGet(\"permissions/effective\")]");

        AssertContainsAll(
            managementService,
            "ValidateProductAccessAsync(productId",
            "_gitLabPermissionService.AuthorizeAsync(productId",
            "GitLabPermissionKeys.IntegrationManage",
            "GetProductConfigsAsync(productId)");

        AssertContainsAll(
            mergeRequestService,
            "_gitLabPermissionService.AuthorizeAsync(productId",
            "_gitLabPermissionService.GetAuthorizedConfigIdsAsync(productId",
            "GitLabPermissionKeys.MergeRequestView",
            "GitLabPermissionKeys.MergeRequestReview",
            "GitLabPermissionKeys.MergeRequestMerge",
            "GetBranchesAsync(productId, configId)",
            "_mergeRequests.ApproveMergeRequestAsync",
            "_mergeRequests.RejectMergeRequestAsync",
            "_mergeRequests.MergeMergeRequestAsync",
            "CompleteMergeRequestActionAsync(productId, configId");

        AssertContainsAll(
            pipelineService,
            "_gitLabPermissionService.AuthorizeAsync(productId",
            "_gitLabPermissionService.GetAuthorizedConfigIdsAsync(productId",
            "GitLabPermissionKeys.PipelineCancel");

        AssertContainsAll(
            connectionStore,
            "IGitLabTokenProtector",
            "ProtectForStorage",
            "_tokenProtector.Protect",
            "UnprotectConfigToken(config)",
            "_tokenProtector.Unprotect",
            "GetProductConfigsAsync(int productId)",
            "WHERE ProductId = @ProductId",
            "AND (@ConfigId IS NULL OR Id = @ConfigId)",
            "AND Id = @ConfigId",
            "dbo.Product_Git_Integrations");

        AssertContainsAll(projectConnector, "GetProductConfigWithTokenAsync(productId, configId)");
        AssertContainsAll(branchClient, "GetBranchCommitsAsync(int productId");
        AssertContainsAll(mergeRequestClient, "CreateMergeRequestAsync(int productId");

        AssertContainsAll(
            accessRepository,
            "HasProductAccessAsync",
            "Product_ID = @ProductId",
            "User_ID = @UserId");

        AssertContainsAll(
            permissionService,
            "EffectivePermissions",
            "GitLabPermissionStates.Inherit",
            "GitLabPermissionStates.Deny",
            "Users cannot grant GitLab permissions to themselves.",
            "ResolveEffectiveAsync");

        AssertContainsAll(
            permissionRepository,
            "GitLab_User_Permissions",
            "ConfigBelongsToProductAsync",
            "GetProductConfigIdsAsync");

        AssertContainsAll(
            dependencyInjection,
            "services.AddScoped<IGitLabIntegrationAccessRepository, GitLabIntegrationAccessRepository>();",
            "services.AddScoped<IGitLabTokenProtector, DeferredGitLabTokenProtector>();",
            "services.AddScoped<IGitLabConnectionStore, GitLabConnectionStore>();",
            "services.AddScoped<IGitLabPermissionRepository, GitLabPermissionRepository>();");

        Assert.DoesNotContain("PersonalAccessToken = item.PersonalAccessToken", connectionStore);
        Assert.DoesNotContain("PersonalAccessToken = request.PersonalAccessToken", controller);

        AssertContainsAll(
            applicationDependencyInjection,
            "services.AddScoped<IGitLabIntegrationManagementService, GitLabIntegrationManagementService>();",
            "services.AddScoped<IGitLabPermissionService, GitLabPermissionService>();");
    }

    private static void AssertContainsAll(string text, params string[] required)
    {
        var missing = required
            .Where(item => !SourceText.Compact(text).Contains(SourceText.Compact(item), StringComparison.Ordinal))
            .ToArray();

        Assert.Empty(missing);
    }

    private static string ReadSource(params string[] segments)
    {
        return PartialSource.Read(Path.Combine(new[] { RepositoryRoot }.Concat(segments).ToArray()));
    }

    private static string LocateRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "TaskRite.Api.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate TaskRite.Api.sln from the test output directory.");
    }
}
