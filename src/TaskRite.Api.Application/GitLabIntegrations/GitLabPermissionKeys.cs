namespace TaskRite.Api.Application.GitLabIntegrations;

public static class GitLabPermissionKeys
{
    public const string RepositoryView = "gitlab.repository.view";
    public const string MergeRequestView = "gitlab.mr.view";
    public const string MergeRequestCreate = "gitlab.mr.create";
    public const string MergeRequestComment = "gitlab.mr.comment";
    public const string MergeRequestReview = "gitlab.mr.review";
    public const string MergeRequestMerge = "gitlab.mr.merge";
    public const string MergeRequestClose = "gitlab.mr.close";
    public const string PipelineView = "gitlab.pipeline.view";
    public const string PipelineLogsView = "gitlab.pipeline.logs.view";
    public const string PipelineRetry = "gitlab.pipeline.retry";
    public const string PipelineCancel = "gitlab.pipeline.cancel";
    public const string PipelinePlay = "gitlab.pipeline.play";
    public const string ArtifactView = "gitlab.artifact.view";
    public const string ArtifactDownload = "gitlab.artifact.download";
    public const string TaskLink = "gitlab.task.link";
    public const string TaskUnlink = "gitlab.task.unlink";
    public const string IntegrationManage = "gitlab.integration.manage";
    public const string PermissionsManage = "gitlab.permissions.manage";

    public static readonly IReadOnlyCollection<string> All = new[]
    {
        RepositoryView,
        MergeRequestView,
        MergeRequestCreate,
        MergeRequestComment,
        MergeRequestReview,
        MergeRequestMerge,
        MergeRequestClose,
        PipelineView,
        PipelineLogsView,
        PipelineRetry,
        PipelineCancel,
        PipelinePlay,
        ArtifactView,
        ArtifactDownload,
        TaskLink,
        TaskUnlink,
        IntegrationManage,
        PermissionsManage
    };
}
