using System.Text.RegularExpressions;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class TaskArchitectureTests
{
    private static readonly string RepositoryRoot = LocateRepositoryRoot();

    [Fact]
    public void TaskCommentContract_RemainsMvcFree()
    {
        var contract = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Application", "Tasks", "ITaskCommentService.cs"));

        Assert.Contains("OperationResult<TaskCommentCreateResult>", contract);
        Assert.DoesNotContain("IActionResult", contract);
        Assert.DoesNotContain("ControllerBase", contract);
        Assert.DoesNotContain("Microsoft.AspNetCore.Mvc", contract);
    }

    [Fact]
    public void TasksController_RoutesCommentEndpointsThroughExtractedService()
    {
        var controller = File.ReadAllText(Path.Combine(RepositoryRoot, "Controllers", "TasksController.cs"));

        Assert.Contains("ITaskCommentService", controller);
        Assert.Contains("_taskCommentService.AddCommentAsync", controller);
        Assert.Contains("_taskCommentService.DeleteCommentAsync", controller);
        Assert.DoesNotContain("Invoke(s => s.AddComment", controller);
        Assert.DoesNotContain("Invoke(s => s.DeleteComment", controller);
    }

    [Fact]
    public void TaskCommentService_PreservesRealtimeAndProductAccessBoundaries()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskCommentService.cs"));

        Assert.Contains("SELECT ProductId FROM Tasks WHERE Id = @Id AND IsDeleted = 0", service);
        Assert.Contains("HasProductAccess", service);
        Assert.Contains("TaskCommentAdded", service);
        Assert.Contains("TaskCommentDeleted", service);
        Assert.Contains("SignalRGroupNames.Product(productId", service);
    }

    [Fact]
    public void TaskNoteContract_RemainsMvcFree()
    {
        var contract = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Application", "Tasks", "ITaskNoteService.cs"));

        Assert.Contains("OperationResult<TaskNoteResult>", contract);
        Assert.DoesNotContain("IActionResult", contract);
        Assert.DoesNotContain("ControllerBase", contract);
        Assert.DoesNotContain("Microsoft.AspNetCore.Mvc", contract);
    }

    [Fact]
    public void TasksController_RoutesNoteEndpointsThroughExtractedService()
    {
        var controller = File.ReadAllText(Path.Combine(RepositoryRoot, "Controllers", "TasksController.cs"));

        Assert.Contains("ITaskNoteService", controller);
        Assert.Contains("_taskNoteService.GetNoteAsync", controller);
        Assert.Contains("_taskNoteService.SaveNoteAsync", controller);
        Assert.DoesNotContain("Invoke(s => s.GetTaskNote", controller);
        Assert.DoesNotContain("Invoke(s => s.SaveTaskNote", controller);
    }

    [Fact]
    public void TaskNoteService_PreservesTaskProductValidationAndSingleNoteBehavior()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskNoteService.cs"));

        Assert.Contains("SELECT ProductId FROM Tasks WHERE Id = @TaskId AND IsDeleted = 0", service);
        Assert.Contains("HasProductAccess", service);
        Assert.Contains("FROM TaskNotes", service);
        Assert.Contains("WHERE TaskId = @TaskId", service);
        Assert.Contains("ORDER BY Id DESC", service);
        Assert.Contains("UPDATE TaskNotes", service);
        Assert.Contains("INSERT INTO TaskNotes", service);
        Assert.DoesNotContain("SendAsync", service);
    }

    [Fact]
    public void TaskSubTaskContract_RemainsMvcFree()
    {
        var contract = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Application", "Tasks", "ITaskSubTaskService.cs"));

        Assert.Contains("OperationResult<IReadOnlyList<TaskSubTaskResult>>", contract);
        Assert.Contains("OperationResult<CreateTaskSubTaskResult>", contract);
        Assert.DoesNotContain("IActionResult", contract);
        Assert.DoesNotContain("ControllerBase", contract);
        Assert.DoesNotContain("Microsoft.AspNetCore.Mvc", contract);
    }

    [Fact]
    public void TasksController_RoutesSubTaskEndpointsThroughExtractedService()
    {
        var controller = File.ReadAllText(Path.Combine(RepositoryRoot, "Controllers", "TasksController.cs"));

        Assert.Contains("ITaskSubTaskService", controller);
        Assert.Contains("_taskSubTaskService.ListAsync", controller);
        Assert.Contains("_taskSubTaskService.CreateAsync", controller);
        Assert.Contains("_taskSubTaskService.UpdateAsync", controller);
        Assert.Contains("_taskSubTaskService.DeleteAsync", controller);
        Assert.DoesNotContain("Invoke(s => s.GetSubTasks", controller);
        Assert.DoesNotContain("Invoke(s => s.AddSubTask", controller);
        Assert.DoesNotContain("Invoke(s => s.UpdateSubTask", controller);
        Assert.DoesNotContain("Invoke(s => s.DeleteSubTask", controller);
    }

    [Fact]
    public void TaskSubTaskService_PreservesParentValidationHistoryAndRealtime()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskSubTaskService.cs"));

        Assert.Contains("SELECT ProductId FROM Tasks WHERE Id = @Id AND IsDeleted = 0", service);
        Assert.Contains("HasProductAccessAsync", service);
        Assert.Contains("WHERE Id = @Id AND TaskId = @TaskId", service);
        Assert.Contains("INSERT INTO TaskSubTasks", service);
        Assert.Contains("UPDATE TaskSubTasks", service);
        Assert.Contains("DELETE FROM TaskSubTasks WHERE Id = @Id AND TaskId = @TaskId", service);
        Assert.Contains("TaskHistoryWriter.AddAsync", service);
        Assert.Contains("INSERT INTO Task_History", File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskHistoryWriter.cs")));
        Assert.Contains("TaskSubTaskCreated", service);
        Assert.Contains("TaskSubTaskUpdated", service);
        Assert.Contains("TaskSubTaskDeleted", service);
        Assert.Equal(3, Regex.Matches(service, @"BroadcastAsync\(\s*access\.Value,").Count);
        Assert.Contains("Group(SignalRGroupNames.Product(productId))", service);
    }

    [Fact]
    public void TaskHistoryContract_RemainsMvcFree()
    {
        var contract = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Application", "Tasks", "ITaskHistoryService.cs"));

        Assert.Contains("OperationResult<IReadOnlyList<TaskHistoryDto>>", contract);
        Assert.DoesNotContain("IActionResult", contract);
        Assert.DoesNotContain("ControllerBase", contract);
        Assert.DoesNotContain("Microsoft.AspNetCore.Mvc", contract);
    }

    [Fact]
    public void TasksController_RoutesHistoryEndpointThroughExtractedService()
    {
        var controller = File.ReadAllText(Path.Combine(RepositoryRoot, "Controllers", "TasksController.cs"));

        Assert.Contains("ITaskHistoryService", controller);
        Assert.Contains("_taskHistoryService.GetHistoryAsync", controller);
        Assert.DoesNotContain("Invoke(s => s.GetTaskHistory", controller);
    }

    [Fact]
    public void TaskHistoryService_PreservesTaskProductAuthorizationAndHistorySql()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskHistoryService.cs"));

        Assert.Contains("SELECT ProductId FROM Tasks WHERE Id = @Id AND IsDeleted = 0", service);
        Assert.Contains("HasProductAccessAsync", service);
        Assert.Contains("FROM Task_History", service);
        Assert.Contains("WHERE Task_ID = @TaskId", service);
        Assert.Contains("ORDER BY Created_At DESC, ID DESC", service);
        Assert.DoesNotContain("SendAsync", service);
        Assert.DoesNotContain("INSERT INTO", service);
        Assert.DoesNotContain("UPDATE ", service);
        Assert.DoesNotContain("DELETE ", service);
    }

    [Fact]
    public void TaskMetadataContract_RemainsMvcFree()
    {
        var contract = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Application", "Tasks", "ITaskMetadataService.cs"));

        Assert.Contains("OperationResult<TaskAssignableResponseResult>", contract);
        Assert.DoesNotContain("IActionResult", contract);
        Assert.DoesNotContain("ControllerBase", contract);
        Assert.DoesNotContain("Microsoft.AspNetCore.Mvc", contract);
    }

    [Fact]
    public void TasksController_RoutesAssignableAssigneesThroughExtractedService()
    {
        var controller = File.ReadAllText(Path.Combine(RepositoryRoot, "Controllers", "TasksController.cs"));

        Assert.Contains("ITaskMetadataService", controller);
        Assert.Contains("_taskMetadataService.GetAssignableAssigneesAsync", controller);
        Assert.DoesNotContain("Invoke(s => s.GetAssignableAssignees", controller);
    }

    [Fact]
    public void TaskMetadataService_PreservesAssignableAssigneeAccessAndTenantScopedUsers()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskMetadataService.cs"));

        Assert.Contains("TaskAccessPolicy.HasProductAccessAsync", service);
        Assert.Contains("FROM Product_Users pu", service);
        Assert.Contains("WHERE pu.Product_ID = @ProductId", service);
        Assert.Contains("AND (pu.IS_DELETED = 0 OR pu.IS_DELETED IS NULL)", service);
        Assert.Contains("AND u.Is_Delete = 0", service);
        Assert.Contains("AND u.Is_Active = 1", service);
        Assert.Contains("UPPER(LTRIM(RTRIM(ISNULL(pu.Role, '')))) <> 'OTHER'", service);
        Assert.Contains("ORDER BY Name", service);
        Assert.DoesNotContain("SendAsync", service);
        Assert.DoesNotContain("INSERT INTO", service);
        Assert.DoesNotContain("UPDATE ", service);
        Assert.DoesNotContain("DELETE ", service);
        Assert.Contains("TaskAccessPolicy.HasProductAccessAsync(connection, productId, userId)", service);
    }

    [Fact]
    public void TaskSprintQueryContract_RemainsMvcFree()
    {
        var contract = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Application", "Tasks", "ITaskSprintQueryService.cs"));

        Assert.Contains("OperationResult<TaskPagedResult<TaskSprintDto>>", contract);
        Assert.DoesNotContain("IActionResult", contract);
        Assert.DoesNotContain("ControllerBase", contract);
        Assert.DoesNotContain("Microsoft.AspNetCore.Mvc", contract);
    }

    [Fact]
    public void TasksController_RoutesSprintListThroughExtractedQueryService()
    {
        var controller = File.ReadAllText(Path.Combine(RepositoryRoot, "Controllers", "TasksController.cs"));

        Assert.Contains("ITaskSprintQueryService", controller);
        Assert.Contains("_taskSprintQueryService.GetSprintsAsync", controller);
        Assert.DoesNotContain("Invoke(s => s.GetSprints", controller);
        Assert.DoesNotContain("Invoke(s => s.GetTasksBySprint", controller);
    }

    [Fact]
    public void TaskSprintQueryService_PreservesProductAccessPagingAndSprintSql()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskSprintQueryService.cs"));

        Assert.Contains("HasProductAccessAsync", service);
        Assert.Contains("FROM TaskSprints", service);
        Assert.Contains("WHERE ProductId = @ProductId", service);
        Assert.Contains("AND IsDeleted = 0", service);
        Assert.Contains("Math.Min(pageSize, 250)", service);
        Assert.Contains("OFFSET @Offset ROWS", service);
        Assert.Contains("FETCH NEXT @PageSize ROWS ONLY", service);
        Assert.Contains("WHEN 'active' THEN 0", service);
        Assert.Contains("WHEN 'planned' THEN 1", service);
        Assert.Contains("WHEN 'completed' THEN 2", service);
        Assert.Contains("Id DESC", service);
        Assert.DoesNotContain("TaskSprintAssignments", service);
        Assert.DoesNotContain("TaskComments", service);
        Assert.DoesNotContain("TaskAttachments", service);
        Assert.DoesNotContain("SendAsync", service);
        Assert.DoesNotContain("INSERT INTO", service);
        Assert.DoesNotContain("UPDATE ", service);
        Assert.DoesNotContain("DELETE ", service);
        Assert.Contains("TaskAccessPolicy.HasProductAccessAsync(connection, productId, userId)", service);
    }

    [Fact]
    public void TaskSprintCommandContract_RemainsMvcFree()
    {
        var contract = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Application", "Tasks", "ITaskSprintCommandService.cs"));

        Assert.Contains("OperationResult<CreateSprintResult>", contract);
        Assert.Contains("OperationResult> ActivateSprintAsync", contract);
        Assert.Contains("OperationResult> CompleteSprintAsync", contract);
        Assert.DoesNotContain("IActionResult", contract);
        Assert.DoesNotContain("ControllerBase", contract);
        Assert.DoesNotContain("Microsoft.AspNetCore.Mvc", contract);
    }

    [Fact]
    public void TasksController_RoutesSprintMutationsThroughExtractedCommandService()
    {
        var controller = File.ReadAllText(Path.Combine(RepositoryRoot, "Controllers", "TasksController.cs"));

        Assert.Contains("ITaskSprintCommandService", controller);
        Assert.Contains("_taskSprintCommandService.CreateSprintAsync", controller);
        Assert.Contains("_taskSprintCommandService.ActivateSprintAsync", controller);
        Assert.Contains("_taskSprintCommandService.CompleteSprintAsync", controller);
        Assert.DoesNotContain("Invoke(s => s.CreateSprint", controller);
        Assert.DoesNotContain("Invoke(s => s.ActivateSprint", controller);
        Assert.DoesNotContain("Invoke(s => s.CompleteSprint", controller);
        Assert.DoesNotContain("Invoke(s => s.UpdateTaskSprints", controller);
        Assert.DoesNotContain("Invoke(s => s.UpdateTaskSprint", controller);
    }

    [Fact]
    public void TaskSprintCommandService_PreservesLifecyclePermissionsTransactionsAndHistory()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskSprintCommandService.cs"));
        var planning = PartialSource.Read(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskSprintCommandService.cs"));
        var store = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "SprintPlanningStore.cs"));
        var completionFile = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskSprintCommandService.Completion.cs"));
        var completion = completionFile.Split("public async Task<OperationResult> CompleteSprintAsync", StringSplitOptions.None)[1];

        Assert.Contains("HasProductAccessAsync", service);
        Assert.Contains("CanManageSprintsAsync", service);
        Assert.Contains("TaskWriteAuthorization.CanManageSprintsAsync", service);
        var authorization = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Authorization", "TaskWriteAuthorization.cs"));
        Assert.Contains("Product_User_Permissions", authorization);
        Assert.Contains("Can_Manage_Sprints", authorization);
        Assert.Contains("BeginTransactionAsync", service);
        Assert.Contains("INSERT INTO TaskSprints", service);
        Assert.Contains("'planned'", service);
        Assert.Contains("CapacityPoints", service);
        Assert.Contains("SprintPlanningStore.TryLockProductAsync", service);
        Assert.Contains("tx.LockAsync(", store);
        Assert.Contains("TaskSprintActivation:", store);
        Assert.Contains("Status = 'active'", service);
        Assert.Contains("Status='completed'", completion);
        Assert.Contains("SprintCreated", service);
        Assert.Contains("SprintActivated", service);
        Assert.Contains("SprintCompleted", completion);
        Assert.Contains("CompletedAt={TurkeySqlTime.Now}", completion);
        Assert.Contains("BeginLockingTransactionAsync", completion);
        Assert.Contains("TaskAccessPolicy.HasProductAccessAsync", completion);
        Assert.Contains("TaskWriteAuthorization.CanManageSprintsAsync", completion);
        Assert.Contains("SprintPlanningStore.LockProductAsync", completion);
        Assert.Contains("sprint.Status != \"active\"", completion);
        Assert.Contains("sprint.SprintRevision != request.ExpectedSprintRevision", completion);
        Assert.Contains("SprintPlanningRules.RevisionsMatch", completion);
        Assert.Contains("TaskConcurrency.ArmAsync", completion);
        Assert.Contains("changed != 1", completion);
        Assert.Contains("INSERT INTO dbo.SprintClosures", completion);
        Assert.Contains("INSERT INTO dbo.SprintClosureTasks", completion);
        Assert.Contains("INSERT INTO dbo.SprintCompletionRequests", completion);
        Assert.True(completion.IndexOf("CanManageSprintsAsync", StringComparison.Ordinal) < completion.IndexOf("INSERT INTO dbo.SprintClosures", StringComparison.Ordinal));
        Assert.True(completion.IndexOf("RevisionsMatch", StringComparison.Ordinal) < completion.IndexOf("CaptureDailyAsync", StringComparison.Ordinal));
        Assert.True(completion.IndexOf("SprintEventOutbox.EnqueueAsync", StringComparison.Ordinal) < completion.IndexOf("tx.CommitAsync", StringComparison.Ordinal));
        Assert.True(completion.IndexOf("tx.CommitAsync", StringComparison.Ordinal) < completion.IndexOf("TryDispatchPlanningEventsAsync", StringComparison.Ordinal));
        Assert.DoesNotContain("ControllerBase", planning);
        Assert.DoesNotContain("IActionResult", planning);
        Assert.DoesNotContain("ControllerBase", service);
        Assert.DoesNotContain("IActionResult", service);
    }

    [Fact]
    public void TaskSprintAssignmentContract_RemainsMvcFree()
    {
        var contract = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Application", "Tasks", "ITaskSprintAssignmentService.cs"));

        Assert.Contains("OperationResult<SuccessResponseDto>", contract);
        Assert.Contains("UpdateTaskSprintsAsync", contract);
        Assert.Contains("UpdateTaskSprintAsync", contract);
        Assert.DoesNotContain("IActionResult", contract);
        Assert.DoesNotContain("ControllerBase", contract);
        Assert.DoesNotContain("Microsoft.AspNetCore.Mvc", contract);
    }

    [Fact]
    public void TasksController_RoutesSprintAssignmentsThroughExtractedService()
    {
        var controller = File.ReadAllText(Path.Combine(RepositoryRoot, "Controllers", "TasksController.cs"));

        Assert.Contains("ITaskSprintAssignmentService", controller);
        Assert.Contains("_taskSprintAssignmentService.UpdateTaskSprintsAsync", controller);
        Assert.Contains("_taskSprintAssignmentService.UpdateTaskSprintAsync", controller);
        Assert.DoesNotContain("Invoke(s => s.UpdateTaskSprints", controller);
        Assert.DoesNotContain("Invoke(s => s.UpdateTaskSprint", controller);
    }

    [Fact]
    public void TaskSprintAssignmentService_PreservesTaskAuthorizationSameProductHistoryAndRealtime()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskSprintAssignmentService.cs"));

        Assert.Contains("SELECT Id, ProductId", service);
        Assert.Contains("FROM Tasks", service);
        Assert.Contains("WHERE Id = @Id", service);
        Assert.Contains("AND IsDeleted = 0", service);
        Assert.Contains("HasProductAccessAsync(connection, task.ProductId, userId)", service);
        Assert.Contains("TaskWriteAuthorization.CanEditAsync(connection, taskId, task.ProductId, userId)", service);
        Assert.Contains("SprintBelongsToProductAsync(connection, sprintId, task.ProductId)", service);
        Assert.Contains("request.SprintIds?.Distinct().ToList()", service);
        Assert.Contains("UPDATE TaskSprintAssignments", service);
        Assert.Contains("SET IsDeleted = 1", service);
        Assert.Contains("DeletedBy = @UserId", service);
        Assert.Contains("INSERT INTO TaskSprintAssignments", service);
        Assert.Contains("BeginTransactionAsync", service);
        Assert.Contains("TaskHistoryWriter.AddAsync", service);
        Assert.Contains("\"Field Updated\"", service);
        Assert.Contains("\"Sprint\"", service);
        Assert.Contains("Task moved to the backlog", service);
        Assert.Contains("Task sprint memberships updated", service);
        Assert.Contains("await tx.CommitAsync()", service);
        Assert.Contains("SendAsync(\"TaskUpdated\"", service);
        Assert.Contains("SignalRGroupNames.Product(task.ProductId)", service);
        Assert.Contains("TaskSprintChangeSnapshot.LoadAsync", service);
        Assert.Contains("SprintIds = taskSprintItems.Select(x => x.Id).ToList()",
            File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskSprintChangeSnapshot.cs")));
        Assert.DoesNotContain("ControllerBase", service);
        Assert.DoesNotContain("IActionResult", service);
    }

    [Fact]
    public void TaskFieldMutationContract_RemainsMvcFree()
    {
        var contract = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Application", "Tasks", "ITaskFieldMutationService.cs"));

        Assert.Contains("OperationResult<SuccessResponseDto>", contract);
        Assert.Contains("UpdateColumnAsync", contract);
        Assert.Contains("UpdateAssigneeAsync", contract);
        Assert.DoesNotContain("IActionResult", contract);
        Assert.DoesNotContain("ControllerBase", contract);
        Assert.DoesNotContain("Microsoft.AspNetCore.Mvc", contract);
    }

    [Fact]
    public void TasksController_RoutesFieldMutationsThroughExtractedService()
    {
        var controller = File.ReadAllText(Path.Combine(RepositoryRoot, "Controllers", "TasksController.cs"));

        Assert.Contains("ITaskFieldMutationService", controller);
        Assert.Contains("_taskFieldMutationService.UpdateColumnAsync", controller);
        Assert.Contains("_taskFieldMutationService.UpdateAssigneeAsync", controller);
        Assert.DoesNotContain("Invoke(s => s.UpdateTaskColumn", controller);
        Assert.DoesNotContain("Invoke(s => s.UpdateTaskAssignee", controller);
    }

    [Fact]
    public void TaskFieldMutationService_PreservesColumnAssigneeAuthorizationHistoryAndRealtime()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskFieldMutationService.cs"));
        var assignees = TaskSource("TaskAssigneeResolver.cs");
        var updatedEvent = TaskSource("TaskFieldUpdatedEvent.cs");

        Assert.Contains("LoadTaskAsync(connection, taskId)", service);
        Assert.Contains("HasProductAccessAsync(connection, task.ProductId, userId)", service);
        Assert.Contains("TaskWriteAuthorization.CanEditAsync(connection, task.Id, task.ProductId, userId)", service);
        Assert.Contains("GetProductColumnAsync(connection, task.ProductId", service);
        Assert.Contains("AND ProductId = @ProductId", service);
        Assert.Contains("UPDATE Tasks", service);
        Assert.Contains("ProductColumnId = @ProductColumnId", service);
        Assert.Contains("CompletionAt = CASE WHEN LOWER", service);
        Assert.Contains("\"ProductColumn\"", service);
        Assert.Contains("TaskAssigneeResolver.ResolveAsync(connection, tx, task.ProductId, selection)", service);
        Assert.Contains("ResolveAssigneePrincipalIdAsync", assignees);
        Assert.Contains("IsPrincipalAssignableToProductAsync", assignees);
        Assert.Contains("FROM Product_Users pu", assignees);
        Assert.Contains("AssigneePrincipalId = @AssigneePrincipalId", service);
        Assert.Contains("\"Assignee\"", service);
        Assert.Contains("TaskHistoryWriter.AddFieldChangeAsync", service);
        Assert.Contains("await tx.CommitAsync()", service);
        Assert.Contains("SendAsync(\"TaskUpdated\"", service);
        Assert.Contains("SignalRGroupNames.Product(task.ProductId)", service);
        Assert.Contains("ProductColumnId = task.ProductColumnId", updatedEvent);
        Assert.Contains("AssigneePrincipalId = task.AssigneePrincipalId", updatedEvent);
        Assert.DoesNotContain("ControllerBase", service);
        Assert.DoesNotContain("IActionResult", service);
    }

    [Fact]
    public void TaskAttachmentContract_RemainsMvcFree()
    {
        var contract = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Application", "Tasks", "ITaskAttachmentService.cs"));

        Assert.Contains("OperationResult<CreateAttachmentResponseDto>", contract);
        Assert.Contains("OperationResult<SuccessResponseDto>", contract);
        Assert.Contains("AddAttachmentAsync", contract);
        Assert.Contains("DeleteAttachmentAsync", contract);
        Assert.DoesNotContain("IActionResult", contract);
        Assert.DoesNotContain("ControllerBase", contract);
        Assert.DoesNotContain("Microsoft.AspNetCore.Mvc", contract);
    }

    [Fact]
    public void TasksController_RoutesAttachmentMutationsThroughExtractedService()
    {
        var controller = File.ReadAllText(Path.Combine(RepositoryRoot, "Controllers", "TasksController.cs"));

        Assert.Contains("ITaskAttachmentService", controller);
        Assert.Contains("_taskAttachmentService.AddAttachmentAsync", controller);
        Assert.Contains("_taskAttachmentService.DeleteAttachmentAsync", controller);
        Assert.DoesNotContain("Invoke(s => s.AddAttachment", controller);
        Assert.DoesNotContain("Invoke(s => s.DeleteAttachment", controller);
    }

    [Fact]
    public void TaskAttachmentService_PreservesTaskProductAuthorizationAndRelationshipValidation()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskAttachmentService.cs"));

        Assert.Contains("SELECT Id, ProductId FROM Tasks WHERE Id = @Id AND IsDeleted = 0", service);
        Assert.Equal(2, service.Split("TaskAccessPolicy.HasProductAccessAsync(connection, task.ProductId, userId)").Length - 1);
        Assert.Contains("INSERT INTO dbo.TaskAttachments", service);
        Assert.Contains("VALUES (@TaskId, @Name, @Url, @Size, {TurkeySqlTime.Now}, @UploadedBy)", service);
        Assert.Contains("DELETE FROM TaskAttachments WHERE Id = @Id AND TaskId = @TaskId", service);
        Assert.Contains("deletedRows == 0", service);
        Assert.Contains("OperationResult<SuccessResponseDto>.NotFound", service);
        Assert.DoesNotContain("ControllerBase", service);
        Assert.DoesNotContain("IActionResult", service);
        Assert.DoesNotContain("SendAsync", service);
        Assert.DoesNotContain("Task_History", service);
    }

    [Fact]
    public void TaskCommandContract_RemainsMvcFree()
    {
        var contract = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Application", "Tasks", "ITaskCommandService.cs"));

        Assert.Contains("OperationResult<CreateSubTaskResponseDto>", contract);
        Assert.Contains("OperationResult<SuccessResponseDto>", contract);
        Assert.Contains("CreateTaskAsync", contract);
        Assert.Contains("UpdateTaskAsync", contract);
        Assert.Contains("DeleteTaskAsync", contract);
        Assert.DoesNotContain("IActionResult", contract);
        Assert.DoesNotContain("ControllerBase", contract);
        Assert.DoesNotContain("Microsoft.AspNetCore.Mvc", contract);
    }

    [Fact]
    public void TasksController_RoutesLifecycleCommandsThroughExtractedCommandService()
    {
        var controller = File.ReadAllText(Path.Combine(RepositoryRoot, "Controllers", "TasksController.cs"));

        Assert.Contains("ITaskCommandService", controller);
        Assert.Contains("_taskCommandService.CreateTaskAsync(request", controller);
        Assert.Contains("_taskCommandService.UpdateTaskAsync(id", controller);
        Assert.Contains("_taskCommandService.DeleteTaskAsync(id", controller);
        Assert.Contains("StatusCode(201, result.Value)", controller);
        Assert.DoesNotContain("Invoke(s => s.CreateTask(", controller);
        Assert.DoesNotContain("Invoke(s => s.UpdateTask", controller);
        Assert.DoesNotContain("Invoke(s => s.DeleteTask", controller);
    }

    [Fact]
    public void TaskCommandService_PreservesCreateValidationAuthorizationTransactionRealtime()
    {
        var service = PartialSource.Read(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskCommandService.cs"));
        var assignees = TaskSource("TaskAssigneeResolver.cs");
        var sprints = TaskSource("TaskSprintLookup.cs");

        Assert.Contains("CheckRequiredFields<CreateSubTaskResponseDto>(request.Title, request.ProductColumnId, userId)", service);
        Assert.Contains("string.IsNullOrWhiteSpace(title)", service);
        Assert.Contains("string.IsNullOrWhiteSpace(Name)", assignees);
        Assert.Contains("!productColumnId.HasValue", service);
        Assert.Contains("HasProductAccessAsync(connection, request.ProductId, userId)", service);
        Assert.Contains("TaskColumnLock.TakeAsync(connection, tx, request.ProductColumnId!.Value, request.ProductId)", service);
        Assert.Contains("SprintsBelongToProductAsync(connection, request.SprintIds, request.ProductId)", service);
        Assert.Contains("SprintBelongsToProductAsync(connection, sprintId, productId)", sprints);
        Assert.Contains("TaskAssigneeResolver.ResolveWithUserFallbackAsync(connection, tx, request.ProductId", service);
        Assert.Contains("ResolveAssigneePrincipalIdAsync", assignees);
        Assert.Contains("IsPrincipalAssignableToProductAsync", assignees);
        Assert.Contains("BeginTransactionAsync", service);
        Assert.Contains("INSERT INTO Tasks", service);
        Assert.Contains("INSERT INTO TaskSprintAssignments", service);
        Assert.Contains("\"Task Created\"", service);
        Assert.Contains("await tx.CommitAsync()", service);
        Assert.Contains("SendAsync(\"TaskCreated\"", service);
        Assert.DoesNotContain("IGitLabBranchClient", service);
        Assert.DoesNotContain("IGitLabConnectionStore", service);
        Assert.DoesNotContain("IGitLabMergeRequestClient", service);
        Assert.DoesNotContain("IGitLabPipelineClient", service);
        Assert.DoesNotContain("CreateTaskBranch", service);
        Assert.DoesNotContain("ControllerBase", service);
        Assert.DoesNotContain("IActionResult", service);
    }

    [Fact]
    public void TaskCommandService_PreservesDeleteAuthorizationSoftDeleteHistoryRealtime()
    {
        var service = PartialSource.Read(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskCommandService.cs"));
        var deleteMethod = service
            .Split("public async Task<OperationResult<SuccessResponseDto>> DeleteTaskAsync", StringSplitOptions.None)[1]
            .Split("public async Task<OperationResult<SuccessResponseDto>> UpdateTaskAsync", StringSplitOptions.None)[0];

        Assert.Contains("SELECT ProductId FROM Tasks WHERE Id = @Id AND IsDeleted = 0", service);
        Assert.Contains("HasProductAccessAsync(connection, productId.Value, userId)", service);
        Assert.Contains("TaskWriteAuthorization.CanDeleteAsync(connection, productId.Value, userId)", service);
        Assert.Contains("TaskWriteAuthorization.CanDeleteAsync", service);
        var authorization = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Authorization", "TaskWriteAuthorization.cs"));
        Assert.Contains("Can_Delete_Tasks", authorization);
        Assert.Contains("UPDATE Tasks", service);
        Assert.Contains("IsDeleted = 1", service);
        Assert.Contains("DeletedAt = {TurkeySqlTime.Now}", service);
        Assert.Contains("DeletedBy = @UserId", service);
        Assert.Contains("\"Task Deleted\"", service);
        Assert.Contains("Task soft deleted", service);
        Assert.Contains("SendAsync(\"TaskDeleted\"", service);
        Assert.DoesNotContain("TaskAttachments", deleteMethod);
        Assert.DoesNotContain("TaskComments", deleteMethod);
        Assert.DoesNotContain("TaskSprintAssignments", deleteMethod);
        Assert.DoesNotContain("ControllerBase", service);
        Assert.DoesNotContain("IActionResult", service);
    }

    [Fact]
    public void TaskCommandService_PreservesGenericUpdateAtomicValidationHistoryRealtime()
    {
        var service = PartialSource.Read(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskCommandService.cs"));
        var updateMethod = TaskSource("TaskCommandService.Update.cs")
            .Split("public async Task<OperationResult<SuccessResponseDto>> UpdateTaskAsync", StringSplitOptions.None)[1];
        var assignees = TaskSource("TaskAssigneeResolver.cs");
        var changes = TaskSource("TaskFieldChanges.cs");
        var history = TaskSource("TaskHistoryWriter.cs");

        Assert.Contains("CheckRequiredFields<SuccessResponseDto>(request.Title, request.ProductColumnId, userId)", updateMethod);
        Assert.Contains("update.Request.Assignee)", updateMethod);
        Assert.Contains("string.IsNullOrWhiteSpace(Name)", assignees);
        Assert.Contains("GetTaskProductIdAsync(connection, taskId)", updateMethod);
        Assert.Contains("SELECT ProductId FROM Tasks WHERE Id = @Id AND IsDeleted = 0", service);
        Assert.Contains("HasProductAccessAsync(connection, productId.Value, userId)", updateMethod);
        Assert.Contains("TaskWriteAuthorization.CanEditAsync(connection, taskId, productId.Value, userId)", updateMethod);
        Assert.Contains("TaskColumnLock.TakeAsync(connection, tx, update.Request.ProductColumnId!.Value, update.ProductId)", updateMethod);
        Assert.Contains("SprintsBelongToProductAsync(connection, request.SprintIds, productId.Value)", updateMethod);
        Assert.Contains("HasActiveGitLabIntegrationAsync(connection, productId.Value)", updateMethod);
        Assert.Contains("BeginTransactionAsync", updateMethod);
        Assert.Contains("UPDATE Tasks", updateMethod);
        Assert.Contains("CompletionAt =", updateMethod);
        Assert.Contains("UPDATE TaskSprintAssignments", updateMethod);
        Assert.Contains("INSERT INTO TaskSprintAssignments", updateMethod);
        Assert.Contains("TaskHistoryWriter.AddFieldChangeAsync", updateMethod);
        Assert.Contains("\"Field Updated\"", history);
        Assert.Contains("TaskFieldChanges.Between", updateMethod);
        Assert.Contains("\"BranchName\"", changes);
        Assert.Contains("\"Sprint\"", updateMethod);
        Assert.Contains("await tx.CommitAsync()", updateMethod);
        Assert.Contains("SendAsync(\"TaskUpdated\"", updateMethod);
        Assert.DoesNotContain("CreateTaskBranch", updateMethod);
        Assert.DoesNotContain("IGitLabBranchClient", updateMethod);
        Assert.DoesNotContain("IGitLabConnectionStore", updateMethod);
        Assert.DoesNotContain("IGitLabMergeRequestClient", updateMethod);
        Assert.DoesNotContain("IGitLabPipelineClient", updateMethod);
        Assert.DoesNotContain("ControllerBase", service);
        Assert.DoesNotContain("IActionResult", service);
    }

    [Fact]
    public void TaskDevelopmentContract_RemainsMvcFree()
    {
        var contract = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Application", "Tasks", "ITaskDevelopmentService.cs"));

        Assert.Contains("OperationResult<IReadOnlyList<TaskGitCommitDto>>", contract);
        Assert.Contains("OperationResult<CreateTaskBranchResponseDto>", contract);
        Assert.Contains("GetGitCommitsAsync", contract);
        Assert.Contains("CreateBranchAsync", contract);
        Assert.DoesNotContain("IActionResult", contract);
        Assert.DoesNotContain("ControllerBase", contract);
        Assert.DoesNotContain("Microsoft.AspNetCore.Mvc", contract);
    }

    [Fact]
    public void TasksController_RoutesDevelopmentEndpointsThroughExtractedService()
    {
        var controller = File.ReadAllText(Path.Combine(RepositoryRoot, "Controllers", "TasksController.cs"));

        Assert.Contains("ITaskDevelopmentService", controller);
        Assert.Contains("_taskDevelopmentService.GetGitCommitsAsync", controller);
        Assert.Contains("_taskDevelopmentService.CreateBranchAsync", controller);
        Assert.Contains("ToTaskBranchErrorResult", controller);
        Assert.DoesNotContain("ITasksService", controller);
        Assert.DoesNotContain("_tasksService", controller);
        Assert.DoesNotContain("Invoke(", controller);
    }

    [Fact]
    public void TaskDevelopmentService_PreservesTaskAuthorizationGitLabClientBoundaryHistoryNoRealtime()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskDevelopmentService.cs"));

        Assert.Contains("SELECT Id, ProductId, BranchName, BranchStartSha, GitLabIntegrationId", service);
        Assert.Contains("SELECT Id, ProductId, Title, BranchName, BranchStartSha, GitLabIntegrationId", service);
        Assert.Contains("WHERE Id = @Id AND IsDeleted = 0", service);
        Assert.Contains("HasProductAccessAsync(connection, task.ProductId, userId)", service);
        Assert.Contains("IGitLabPermissionService", service);
        Assert.Contains("_gitLabPermissionService.AuthorizeAsync", service);
        Assert.Contains("GitLabPermissionKeys.RepositoryView", service);
        Assert.Contains("GitLabPermissionKeys.TaskLink", service);
        Assert.Contains("gitLabAccess.ToFailure<IReadOnlyList<TaskGitCommitDto>>()", service);
        Assert.Contains("gitLabAccess.ToFailure<CreateTaskBranchResponseDto>()", service);
        Assert.Contains("_gitLabIntegrationService.GetBranchCommitsSinceAsync", service);
        Assert.Contains("_gitLabIntegrationService.GetBranchCommitsAsync", service);
        Assert.Contains("_gitLabIntegrationService.CreateBranchIfConfiguredAsync", service);
        Assert.Contains("task.ProductId", service);
        Assert.Contains("request.GitLabConfigId ?? task.GitLabIntegrationId", service);
        Assert.Contains("BuildTaskBranchName(request.TaskId, task.Title)", service);
        Assert.Contains("BeginTransactionAsync", service);
        Assert.Contains("UPDATE Tasks", service);
        Assert.Contains("BranchName = @BranchName", service);
        Assert.Contains("BranchStartSha = @BranchStartSha", service);
        Assert.Contains("GitLabIntegrationId = @GitLabIntegrationId", service);
        Assert.Contains("TaskHistoryWriter.AddAsync", service);
        Assert.Contains("INSERT INTO Task_History", File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskHistoryWriter.cs")));
        Assert.Contains("\"Field Updated\"", service);
        Assert.Contains("\"BranchName\"", service);
        Assert.DoesNotContain("ControllerBase", service);
        Assert.DoesNotContain("IActionResult", service);
        Assert.DoesNotContain("SendAsync", service);
        Assert.DoesNotContain("IHubContext", service);
        Assert.DoesNotContain("PersonalAccessToken", service);
    }

    [Fact]
    public void TaskDevelopmentService_AuthorizesGitLabRepositoryBeforeExternalCalls()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskDevelopmentService.cs"));
        var commitsMethod = service
            .Split("public async Task<OperationResult<IReadOnlyList<TaskGitCommitDto>>> GetGitCommitsAsync", StringSplitOptions.None)[1]
            .Split("public async Task<OperationResult<CreateTaskBranchResponseDto>> CreateBranchAsync", StringSplitOptions.None)[0];
        var branchMethod = service
            .Split("public async Task<OperationResult<CreateTaskBranchResponseDto>> CreateBranchAsync", StringSplitOptions.None)[1]
            .Split("internal static string BuildTaskBranchName", StringSplitOptions.None)[0];

        Assert.Contains("HasProductAccessAsync(connection, task.ProductId, userId)", commitsMethod);
        Assert.Contains("HasProductAccessAsync(connection, task.ProductId, userId)", branchMethod);

        Assert.True(
            commitsMethod.IndexOf("_gitLabPermissionService.AuthorizeAsync", StringComparison.Ordinal) <
            commitsMethod.IndexOf("_gitLabIntegrationService.GetBranchCommitsSinceAsync", StringComparison.Ordinal));
        Assert.True(
            commitsMethod.IndexOf("_gitLabPermissionService.AuthorizeAsync", StringComparison.Ordinal) <
            commitsMethod.IndexOf("_gitLabIntegrationService.GetBranchCommitsAsync", StringComparison.Ordinal));
        Assert.Contains("task.GitLabIntegrationId", commitsMethod);
        Assert.Contains("GitLabPermissionKeys.RepositoryView", commitsMethod);

        Assert.True(
            branchMethod.IndexOf("_gitLabPermissionService.AuthorizeAsync", StringComparison.Ordinal) <
            branchMethod.IndexOf("_gitLabIntegrationService.CreateBranchIfConfiguredAsync", StringComparison.Ordinal));
        Assert.Contains("request.GitLabConfigId ?? task.GitLabIntegrationId", branchMethod);
        Assert.Contains("GitLabPermissionKeys.TaskLink", branchMethod);
    }

    [Fact]
    public void TaskDevelopmentService_CreateBranchIsIdempotentWhenTaskAlreadyLinked()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskDevelopmentService.cs"));
        var branchMethod = service
            .Split("public async Task<OperationResult<CreateTaskBranchResponseDto>> CreateBranchAsync", StringSplitOptions.None)[1]
            .Split("internal static string BuildTaskBranchName", StringSplitOptions.None)[0];

        Assert.Contains("if (!string.IsNullOrWhiteSpace(task.BranchName))", branchMethod);
        Assert.Contains("BranchName = task.BranchName", branchMethod);
        Assert.Contains("BranchStartSha = task.BranchStartSha", branchMethod);
        Assert.Contains("RemoteBranchCreated = false", branchMethod);

        Assert.True(
            branchMethod.IndexOf("if (!string.IsNullOrWhiteSpace(task.BranchName))", StringComparison.Ordinal) <
            branchMethod.IndexOf("_gitLabIntegrationService.CreateBranchIfConfiguredAsync", StringComparison.Ordinal));

        var existingBranchBlock = branchMethod
            .Split("if (!string.IsNullOrWhiteSpace(task.BranchName))", StringSplitOptions.None)[1]
            .Split("var branchName = string.IsNullOrWhiteSpace(request.BranchName)", StringSplitOptions.None)[0];
        Assert.DoesNotContain("TaskHistoryWriter", existingBranchBlock);
        Assert.DoesNotContain("LinkBranchAsync", existingBranchBlock);
    }

    [Fact]
    public void TaskDevelopmentService_LogsRemoteDbSplitWithoutDeletingBranches()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskDevelopmentService.cs"));
        var branchMethod = service
            .Split("public async Task<OperationResult<CreateTaskBranchResponseDto>> CreateBranchAsync", StringSplitOptions.None)[1]
            .Split("internal static string BuildTaskBranchName", StringSplitOptions.None)[0];

        Assert.Contains("GitLab branch was created or resolved, but TaskRite DB branch link failed", branchMethod);
        Assert.Contains("TaskId={TaskId}", branchMethod);
        Assert.Contains("ProductId={ProductId}", branchMethod);
        Assert.Contains("GitLabConfigId={GitLabConfigId}", branchMethod);
        Assert.Contains("BranchName={BranchName}", branchMethod);
        Assert.Contains("RemoteBranchCreated={RemoteBranchCreated}", branchMethod);
        Assert.DoesNotContain("DeleteBranch", branchMethod);
    }

    [Fact]
    public void GitLabIntegrationService_DetectsExistingBranchAndRecoversAmbiguousCreate()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "GitLabIntegrations", "GitLabBranchClient.cs"));
        var createMethod = service
            .Split("public async Task<GitLabBranchCreateResult?> CreateBranchIfConfiguredAsync", StringSplitOptions.None)[1]
            .Split("private static async Task<string?> GetBranchHeadShaAsync", StringSplitOptions.None)[0];

        Assert.Contains("var preExistingSha = await GetBranchHeadShaAsync(project, branchName);", createMethod);
        Assert.Contains("RemoteBranchCreated = false", createMethod);
        Assert.Contains("catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)", createMethod);
        Assert.Contains("var ambiguousCreateSha = await GetBranchHeadShaAsync(project, branchName);", createMethod);
        Assert.Contains("Success = false", createMethod);

        Assert.True(
            createMethod.IndexOf("var preExistingSha = await GetBranchHeadShaAsync(project, branchName);", StringComparison.Ordinal) <
            createMethod.IndexOf("project.PostAsync", StringComparison.Ordinal));
        Assert.DoesNotContain("DeleteAsync", createMethod);
    }

    [Fact]
    public void CdnService_RemainsOwnerOfFileStorageValidationAndRealtime()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Application", "Cdn", "CdnService.cs"));
        var uploadPolicy = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Application", "Cdn", "CdnUploadPolicy.cs"));
        var authorizer = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Application", "Cdn", "CdnEntityAuthorizer.cs"));

        Assert.Contains("AllowedMimeTypes", uploadPolicy);
        Assert.Contains("AllowedExtensions", uploadPolicy);
        Assert.Contains("IsFileSignatureValid", service);
        Assert.Contains("CheckProductAccountStorageLimitAsync", service);
        Assert.Contains("_storage.SaveAsync", service);
        Assert.Contains("_storage.DeleteIfExistsAsync", service);
        Assert.Contains("_entityAuthorizer.AuthorizeAsync(userId, request.ProductId, request.Module, request.EntityId", service);
        Assert.Contains("IWorkItemAccessService", authorizer);
        Assert.Contains("CanDeleteFileAsync(file, userId", service);
        Assert.Contains("_notifier.FileUploadedAsync", service);
        Assert.Contains("_notifier.FileDeletedAsync", service);
        Assert.Contains("actualProductId.Value != productId", authorizer);
    }

    [Fact]
    public void TaskDetailQueryContract_RemainsMvcFree()
    {
        var contract = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Application", "Tasks", "ITaskDetailQueryService.cs"));

        Assert.Contains("OperationResult<TaskDetailResponseDto>", contract);
        Assert.DoesNotContain("IActionResult", contract);
        Assert.DoesNotContain("ControllerBase", contract);
        Assert.DoesNotContain("Microsoft.AspNetCore.Mvc", contract);
    }

    [Fact]
    public void TasksController_RoutesTaskDetailThroughExtractedQueryService()
    {
        var controller = File.ReadAllText(Path.Combine(RepositoryRoot, "Controllers", "TasksController.cs"));

        Assert.Contains("ITaskDetailQueryService", controller);
        Assert.Contains("_taskDetailQueryService.GetTaskAsync", controller);
        Assert.DoesNotContain("Invoke(s => s.GetTask(id", controller);
    }

    [Fact]
    public void TaskDetailQueryService_PreservesObjectAuthorizationAndProjection()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskDetailQueryService.cs"));

        Assert.Contains("WHERE t.Id = @Id", service);
        Assert.Contains("AND t.IsDeleted = 0", service);
        Assert.Contains("HasProductAccessAsync(connection, task.ProductId, userId)", service);
        Assert.DoesNotContain(
            "productId",
            service.Split("public async Task<OperationResult<TaskDetailResponseDto>> GetTaskAsync", StringSplitOptions.None)[1].Split(')')[0],
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains("TaskSprintAssignments", service);
        Assert.Contains("CASE WHEN ts.Id = @CurrentSprintId", service);
        Assert.Contains("FROM TaskComments tc", service);
        Assert.Contains("AND (tc.IsDeleted = 0 OR tc.IsDeleted IS NULL)", service);
        Assert.Contains("FROM TaskAttachments", service);
        Assert.Contains("AssigneePrincipalId", service);
        Assert.Contains("AssigneeUserId", service);
        Assert.Contains("BranchName", service);
        Assert.DoesNotContain("TaskNotes", service);
        Assert.DoesNotContain("TaskSubTasks", service);
        Assert.DoesNotContain("Task_History", service);
        Assert.DoesNotContain("SendAsync", service);
    }

    [Fact]
    public void TaskDetailQueryService_ChecksProductAuthorizationBeforeFullProjection()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskDetailQueryService.cs"));
        var authorizationLookup = service.IndexOf("var productId = await connection.QueryFirstOrDefaultAsync<int?>", StringComparison.Ordinal);
        var authorizationDecision = service.IndexOf("HasProductAccessAsync(connection, productId.Value, userId)", StringComparison.Ordinal);
        var projection = service.IndexOf("QueryFirstOrDefaultAsync<TaskDetailSqlDto>", StringComparison.Ordinal);

        Assert.True(authorizationLookup >= 0, "Task detail must resolve the persisted task product before loading rich metadata.");
        Assert.True(authorizationDecision > authorizationLookup, "Task detail must authorize against the persisted task product.");
        Assert.True(projection > authorizationDecision, "Task detail must not load projection metadata before entity authorization.");
    }

    [Fact]
    public void TaskListQueryContract_RemainsMvcFree()
    {
        var contract = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Application", "Tasks", "ITaskListQueryService.cs"));

        Assert.Contains("OperationResult<IReadOnlyList<TaskDetailResponseReturnDto>>", contract);
        Assert.Contains("OperationResult<TaskPagedResult<TaskDetailResponseReturnDto>>", contract);
        Assert.DoesNotContain("IActionResult", contract);
        Assert.DoesNotContain("ControllerBase", contract);
        Assert.DoesNotContain("Microsoft.AspNetCore.Mvc", contract);
    }

    [Fact]
    public void TasksController_RoutesTaskListEndpointsThroughExtractedQueryService()
    {
        var controller = File.ReadAllText(Path.Combine(RepositoryRoot, "Controllers", "TasksController.cs"));

        Assert.Contains("ITaskListQueryService", controller);
        Assert.Contains("_taskListQueryService.GetTasksAsync", controller);
        Assert.Contains("_taskListQueryService.GetTasksBySprintAsync", controller);
        Assert.DoesNotContain("Invoke(s => s.GetTasks(", controller);
        Assert.DoesNotContain("Invoke(s => s.GetTasksBySprint", controller);
    }

    [Fact]
    public void TaskListQueryService_PreservesProductAccessFilteringPagingBacklogAndProjection()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskListQueryService.cs"));
        var summary = TaskSource("TaskListQueryService.Summary.cs");
        var composer = TaskSource("TaskListItemComposer.cs");

        Assert.Contains("HasProductAccessAsync(connection, productId, userId)", service);
        Assert.Contains("currentSprintOnly", service);
        Assert.Contains("TaskSprintLookup.GetActiveSprintIdAsync(connection, productId)", service);
        Assert.Contains("TaskSprintAssignments", service);
        Assert.Contains("NOT EXISTS", service);
        Assert.Contains("Math.Min(pageSize, 250)", service);
        Assert.Contains("OFFSET @Offset ROWS", service);
        Assert.Contains("FETCH NEXT @PageSize ROWS ONLY", service);
        Assert.Contains("COUNT(DISTINCT t.Id)", service);
        Assert.Contains("AssigneePrincipalId", service);
        Assert.Contains("AssigneeUserId", service);
        Assert.Contains("BranchName", service);
        Assert.Contains("FROM TaskComments tc", composer);
        Assert.Contains("AND (tc.IsDeleted = 0 OR tc.IsDeleted IS NULL)", composer);
        Assert.Contains("FROM TaskAttachments", composer);
        // Backlog order comes from TaskOrderingSchema (rank table first, legacy BacklogOrder as fallback).
        Assert.Contains("ORDER BY \" + TaskOrderingSchema.BacklogOrderExpression() + @\", t.UpdatedAt DESC", service);
        var ordering = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskOrderingSchema.cs"));
        Assert.Contains("$\"ISNULL({alias}.BacklogOrder, 999999)\"", ordering);
        // The legacy list still does not load subtasks. The separate summary may count them.
        Assert.DoesNotContain("TaskSubTasks", service);
        Assert.DoesNotContain("TaskSubTasks", composer);
        Assert.Contains("SELECT COUNT(1) FROM TaskSubTasks", summary);
        foreach (var source in new[] { service, summary, composer })
        {
            Assert.DoesNotContain("TaskNotes", source);
            Assert.DoesNotContain("Task_History", source);
            Assert.DoesNotContain("SendAsync", source);
            Assert.DoesNotContain("INSERT INTO", source);
            Assert.DoesNotContain("UPDATE ", source);
            Assert.DoesNotContain("DELETE ", source);
        }
        Assert.Contains("TaskAccessPolicy.HasProductAccessAsync(connection, productId, userId)", service);
    }

    [Fact]
    public void LegacyTasksService_IsRemovedAfterFinalMigration()
    {
        var taskRegistration = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", "TaskRegistration.cs"));

        Assert.False(File.Exists(Path.Combine(RepositoryRoot, "Application", "Tasks", "ITasksService.cs")));
        Assert.False(File.Exists(Path.Combine(RepositoryRoot, "Infrastructure", "Tasks", "TasksService.cs")));
        Assert.DoesNotContain("ITasksService", taskRegistration);
        Assert.DoesNotContain("TasksService", taskRegistration);
        Assert.DoesNotContain("TasksService", File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "DependencyInjection.cs")));
        Assert.Contains("services.AddScoped<ITaskDevelopmentService, TaskDevelopmentService>();", taskRegistration);
    }

    private static string TaskSource(string file) =>
        File.ReadAllText(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Infrastructure", "Tasks", file));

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
