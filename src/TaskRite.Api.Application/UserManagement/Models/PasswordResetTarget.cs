namespace TaskRite.Api.Application.UserManagement.Models;

public sealed record PasswordResetTarget(string Username, string Mail, string FullName);
