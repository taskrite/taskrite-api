namespace TaskRite.Api.Application.Common;

// Carries only a public field label, never the submitted value.
public sealed class StorageValidationException(string message) : Exception(message);
