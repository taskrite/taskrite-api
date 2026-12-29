namespace TaskRite.Api.Application.Auth;

public sealed class RegistrationConflictException() : InvalidOperationException("Username or email is already registered.");
