using System.Text.Json.Serialization;
namespace TaskRite.Api.Application.Common.Models;

public class ErrorResponseDto
{
    public string Message { get; set; } = string.Empty;
    public string Error { get; set; } = string.Empty;
}

public class ApiErrorMessageDto
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? code { get; set; }
    public string message { get; set; } = "";
}

public class MessageWithSuccessDto
{
    public string message { get; set; } = "";
    public bool success { get; set; }
}

public class SuccessResponseDto
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Revision { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public object? Task { get; set; }
    public long? SprintRevision { get; set; }
    public string Message { get; set; } = string.Empty;
    public bool Success { get; set; }
}

public class ErrorBodyDto
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? code { get; set; }
    public string error { get; set; } = "";
}

public class ApiSuccessDto
{
    public bool success { get; set; }
}

public class TaskOperationErrorDto
{
    public string? message { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? code { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? reloadRequired { get; set; }
}

public class ActionResponseDto
{
    public bool Success { get; set; }
    public string Action { get; set; } = string.Empty;
}
