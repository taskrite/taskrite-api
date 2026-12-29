namespace TaskRite.Api.Application.Cdn;

// The server must retain the file until SQL/reconciliation can establish the commit outcome.
public sealed class UploadCommitUncertainException : Exception
{
    public UploadCommitUncertainException() : base("Upload result is uncertain. Retry with the same idempotency key.") { }
}
