namespace TaskRite.Api.Application.Billing;

public sealed class AccountQuotaExceededException(string message) : InvalidOperationException(message);
