using System.Text.RegularExpressions;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class TenantIsolationAndWorkerAlertTests
{
    /// <summary>A database name in front of the schema ("SomeDatabase.dbo.Tasks") or a USE statement.</summary>
    private static readonly Regex DatabaseQualifier = new(@"[\w\]]\.\[?dbo\]?\.|\b(?-i:USE)\s+\[?\w+\]?\s*;", RegexOptions.IgnoreCase);

    private static readonly string RepositoryRoot = LocateRepositoryRoot();

    [Fact]
    public void ProductAccessService_UsesProductAndUserScopedMembershipQuery()
    {
        var service = ReadSource("src", "TaskRite.Api.Infrastructure", "Authorization", "ProductAccessService.cs");
        Assert.Contains("ProductMembershipAccess.HasAccessAsync", service);
        var text = ReadSource("src", "TaskRite.Api.Infrastructure", "Authorization", "ProductMembershipAccess.cs");

        Assert.Contains("p.ID=@ProductId", text);
        Assert.Contains("p.Manager_User_ID = @UserId", text);
        Assert.Contains("p.Owner_User_ID = @UserId", text);
        Assert.Contains("Product_Users", text);
        Assert.Contains("pu.Product_ID = p.ID", text);
        Assert.Contains("pu.User_ID = @UserId", text);
    }

    [Fact]
    public void WorkItemAccessService_ResolvesOwningProductBeforeGrantingWorkItemAccess()
    {
        var text = ReadSource("src", "TaskRite.Api.Infrastructure", "Authorization", "WorkItemAccessService.cs");

        Assert.Contains("GetChatGroupProductIdAsync", text);
        Assert.Contains("GetTaskProductIdAsync", text);
        Assert.Contains("GetSupportTicketProductIdAsync", text);
        Assert.Contains("_productAccessService.HasAccessAsync(productId.Value, userId", text);
        Assert.Contains("_productAccessService.HasAccessAsync(productId, userId", text);
        Assert.Contains("ticketProductId.Value != groupProductId.Value", text);
    }

    [Fact]
    public void ChatMutationRepository_DoesNotHardCodeDeploymentDatabase()
    {
        var text = ReadSource("src", "TaskRite.Api.Infrastructure", "Chat", "ChatMutationRepository.cs");

        Assert.DoesNotMatch(DatabaseQualifier, text);
        Assert.Contains("dbo.ChatMessages", text);
        Assert.Contains("dbo.ChatConversationPins", text);
        Assert.Contains("dbo.ChatGroupMembers", text);
        Assert.Contains("UpdatePinnedOrderAsync", text);
    }

    [Fact]
    public void ChatReactionRepository_DoesNotHardCodeDeploymentDatabase()
    {
        var text = ReadSource("src", "TaskRite.Api.Infrastructure", "Chat", "ChatReactionRepository.cs");

        Assert.DoesNotMatch(DatabaseQualifier, text);
        Assert.Contains("dbo.ChatMessageReactions", text);
        Assert.Contains("dbo.ChatMessages", text);
        Assert.Contains("dbo.Users", text);
    }

    [Fact]
    public void ChatPollRepository_DoesNotHardCodeDeploymentDatabase()
    {
        var text = ReadSource("src", "TaskRite.Api.Infrastructure", "Chat", "ChatPollRepository.cs");

        Assert.DoesNotMatch(DatabaseQualifier, text);
        Assert.Contains("dbo.ChatPolls", text);
        Assert.Contains("dbo.ChatPollOptions", text);
        Assert.Contains("dbo.ChatPollVotes", text);
    }

    [Fact]
    public void ChatQueryRepository_DoesNotHardCodeDeploymentDatabase()
    {
        var text = ReadSource("src", "TaskRite.Api.Infrastructure", "Chat", "ChatQueryRepository.cs");

        Assert.DoesNotMatch(DatabaseQualifier, text);
        Assert.Contains("dbo.ChatMessageReads", text);
        Assert.Contains("dbo.ChatGroupMembers", text);
        Assert.Contains("dbo.ChatGroups", text);
        Assert.Contains("dbo.ChatConversationPins", text);
        Assert.Contains("dbo.Tasks", text);
        Assert.Contains("dbo.Support_Tickets", text);
    }

    [Fact]
    public void ChatSharedItemQueries_AreScopedToConversationProduct()
    {
        var text = ReadSource("src", "TaskRite.Api.Infrastructure", "Chat", "ChatQueryRepository.cs");

        Assert.Contains("g.ProductId", text);
        Assert.Contains("t.ProductId = taskShares.ProductId", text);
        Assert.Contains("st.Product_ID = ticketShares.ProductId", text);
    }

    [Fact]
    public void BillingRepository_UsageQueriesAreAccountScoped()
    {
        var text = ReadSource("src", "TaskRite.Api.Infrastructure", "Billing", "BillingRepository.cs");

        Assert.Contains("\"MaxProducts\" => \"SELECT COUNT(1) FROM dbo.Products WHERE AccountId = @AccountId AND Deleted_At IS NULL\"", text);
        Assert.Contains("\"MaxUsers\" => \"SELECT COUNT(1) FROM dbo.AccountUsers WHERE AccountId = @AccountId AND IsDeleted = 0\"", text);
        Assert.Contains("p.AccountId = @AccountId", text);
        Assert.Contains("GetAccountIdForProductAsync", text);
    }

    [Fact]
    public void MigratedRepositories_DoNotHardCodeDeploymentDatabase()
    {
        var repositoryPaths = new[]
        {
            new[] { "src", "TaskRite.Api.Infrastructure", "Products", "ProductRepository.cs" },
            new[] { "src", "TaskRite.Api.Infrastructure", "Products", "ProductMemberRepository.cs" },
            new[] { "src", "TaskRite.Api.Infrastructure", "Products", "ProductInvitationRepository.cs" },
            new[] { "src", "TaskRite.Api.Infrastructure", "Products", "ProductInvitationRepository.Acceptance.cs" },
            new[] { "src", "TaskRite.Api.Infrastructure", "Calendar", "CalendarRepository.cs" },
            new[] { "src", "TaskRite.Api.Infrastructure", "Dashboard", "DashboardRepository.cs" },
            new[] { "src", "TaskRite.Api.Infrastructure", "Departments", "DepartmentRepository.cs" },
            new[] { "src", "TaskRite.Api.Infrastructure", "Departments", "DepartmentCategoryRepository.cs" },
            new[] { "src", "TaskRite.Api.Infrastructure", "Departments", "DepartmentMemberRepository.cs" },
            new[] { "src", "TaskRite.Api.Infrastructure", "Checkout", "CheckoutRepository.cs" },
            new[] { "src", "TaskRite.Api.Infrastructure", "Billing", "BillingRepository.cs" },
            new[] { "src", "TaskRite.Api.Infrastructure", "Billing", "BillingRepository.PaymentCompletion.cs" },
            new[] { "src", "TaskRite.Api.Infrastructure", "Billing", "BillingPlanQueries.cs" },
            new[] { "src", "TaskRite.Api.Infrastructure", "Auth", "AuthRepository.cs" },
            new[] { "src", "TaskRite.Api.Infrastructure", "Auth", "AuthRepository.Registration.cs" },
            new[] { "src", "TaskRite.Api.Infrastructure", "Auth", "AuthRepository.LoginOtp.cs" },
            new[] { "src", "TaskRite.Api.Infrastructure", "Auth", "AuthRepository.RefreshTokens.cs" },
            new[] { "src", "TaskRite.Api.Infrastructure", "ForgotPassword", "ForgotPasswordRepository.cs" },
            new[] { "src", "TaskRite.Api.Infrastructure", "Audit", "AuditLogRepository.cs" },
            new[] { "src", "TaskRite.Api.Infrastructure", "UserProfiles", "UserProfileRepository.cs" }
        };

        var violations = new List<string>();
        foreach (var path in repositoryPaths)
        {
            var text = ReadSource(path);
            if (DatabaseQualifier.IsMatch(text))
            {
                violations.Add(string.Join("/", path));
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void ActiveRuntimeCode_DoesNotHardCodeDeploymentDatabase()
    {
        var runtimeRoots = new[]
        {
            Path.Combine(RepositoryRoot, "src"),
            Path.Combine(RepositoryRoot, "Infrastructure"),
            Path.Combine(RepositoryRoot, "Services"),
            Path.Combine(RepositoryRoot, "Hubs"),
            Path.Combine(RepositoryRoot, "Controllers"),
            Path.Combine(RepositoryRoot, "Extensions")
        };

        var violations = runtimeRoots
            .Where(Directory.Exists)
            .SelectMany(root => Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .Where(path => DatabaseQualifier.IsMatch(File.ReadAllText(path)))
            .Select(path => Path.GetRelativePath(RepositoryRoot, path))
            .ToArray();

        Assert.Empty(violations);
    }

    [Fact]
    public void ProductScopedApplicationServices_KeepExplicitProductAccessGuards()
    {
        var guardedServices = new Dictionary<string, string[]>
        {
            ["Dashboard/DashboardService.cs"] = new[] { "_productAccess.HasAccessAsync(productId, _currentUser.UserId" },
            ["Calendar/CalendarService.cs"] = new[]
            {
                "_productAccess.HasAccessAsync(productId, _currentUser.UserId",
                "_productAccess.HasAccessAsync(request.ProductId, _currentUser.UserId"
            },
            ["CustomerTicketing/CustomerTicketOperationsAccess.cs"] = new[] { "_productAccess.HasAccessAsync(productId, _currentUser.UserId" },
            ["CustomerTicketing/CustomerTicketingService.cs"] = new[] { "EnsureProductAccessAsync(productId" },
            ["CustomerTicketing/CustomerTicketCustomerService.cs"] = new[] { "EnsureProductAccessAsync(productId" },
            ["Departments/DepartmentAccessGuard.cs"] = new[] { "_productAccess.HasAccessAsync(productId, _currentUser.UserId" },
            ["Departments/DepartmentService.cs"] = new[] { "_guard.ValidateProductAccessOrManagerAsync(productId" },
            ["Departments/DepartmentMemberService.cs"] = new[] { "_guard.ValidateProductAccessOrManagerAsync(productId" },
            ["ProductUserManagement/ProductUserManagementService.cs"] = new[] { "_productAccess.HasAccessAsync(productId, _currentUser.UserId" },
            ["UserProfiles/UserProfileService.cs"] = new[] { "_productAccess.HasAccessAsync(productId, _currentUser.UserId" },
        };

        var violations = new List<string>();
        foreach (var service in guardedServices)
        {
            var segments = service.Key.Split('/');
            var text = ReadSource(new[] { "src", "TaskRite.Api.Application" }.Concat(segments).ToArray());

            foreach (var requiredGuard in service.Value)
            {
                if (!text.Contains(requiredGuard, StringComparison.Ordinal))
                {
                    violations.Add($"{service.Key} is missing guard: {requiredGuard}");
                }
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void BackgroundWorkers_ReportFailuresThroughAlertService()
    {
        var calendarWorker = ReadSource("src", "TaskRite.Api.Infrastructure", "Calendar", "CalendarReminderBackgroundService.cs");
        var taskWorker = ReadSource("src", "TaskRite.Api.Infrastructure", "Tasks", "TaskDueDateReminderBackgroundService.cs");
        var dependencyInjection = ReadSource("src", "TaskRite.Api.Infrastructure", "DependencyInjection.cs");

        Assert.Contains("IBackgroundWorkerAlertService", calendarWorker);
        Assert.Contains("ReportFailureAsync", calendarWorker);
        Assert.Contains("ConsecutiveFailureCount", calendarWorker);

        Assert.Contains("IBackgroundWorkerAlertService", taskWorker);
        Assert.Contains("ReportFailureAsync", taskWorker);
        Assert.Contains("ConsecutiveFailureCount", taskWorker);

        Assert.Contains("IBackgroundWorkerAlertService, LoggingBackgroundWorkerAlertService", dependencyInjection);
    }

    private static string ReadSource(params string[] segments)
    {
        return File.ReadAllText(Path.Combine(new[] { RepositoryRoot }.Concat(segments).ToArray()));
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
