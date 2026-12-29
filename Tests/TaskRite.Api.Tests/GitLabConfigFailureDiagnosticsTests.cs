using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Application.Common;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Controllers;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class GitLabConfigFailureDiagnosticsTests
{
    private const string Secret = "synthetic-token-and-connection-string-must-never-be-logged";

    [Theory]
    [InlineData(false, "GitLabConfigSave", 71001)]
    [InlineData(true, "GitLabConfigRead", 71002)]
    public async Task FailedConfigurationActionLogsSafeDiagnosticsAndPreservesGeneric500(bool read, string operation, int eventId)
    {
        var management = DispatchProxy.Create<IGitLabIntegrationManagementService, Proxy>();
        ((Proxy)(object)management).Failure = new InvalidOperationException(Secret);
        var permissions = DispatchProxy.Create<IGitLabPermissionService, Proxy>();
        var logger = new Capture();
        var controller = new GitLabIntegrationsController(
            management,
            null!,
            null!,
            permissions,
            logger)
        { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { TraceIdentifier = "synthetic-gitlab-trace" } } };
        var result = read ? await controller.GetConfig(1, default) : await controller.SaveConfig(1, new() { PersonalAccessToken = Secret }, default);
        var response = Assert.IsAssignableFrom<ObjectResult>(result);
        Assert.Equal(500, response.StatusCode);
        Assert.DoesNotContain(Secret, JsonSerializer.Serialize(response.Value));
        Assert.Equal(eventId, logger.Event.Id);
        Assert.Equal(operation, logger.Fields["Operation"]);
        Assert.Equal("synthetic-gitlab-trace", logger.Fields["TraceId"]);
        Assert.Equal("InvalidOperationException", logger.Fields["ExceptionType"]);
        Assert.Null(logger.Exception);
        Assert.DoesNotContain(Secret, logger.Text);
    }

    [Fact]
    public async Task AllowedSaveRetainsSuccessAndDoesNotEmitFailureDiagnostics()
    {
        var management = DispatchProxy.Create<IGitLabIntegrationManagementService, Proxy>();
        var logger = new Capture();
        var controller = new GitLabIntegrationsController(management, null!, null!, DispatchProxy.Create<IGitLabPermissionService, Proxy>(), logger);
        var result = await controller.SaveConfig(1, new(), default);
        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(0, logger.Calls);
    }

    public class Proxy : DispatchProxy
    {
        public Exception? Failure;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IGitLabIntegrationManagementService.SaveConfigAsync))
                return Failure == null
                    ? Task.FromResult(OperationResult<GitLabIntegrationSuccessResponseDto>.Success(new() { Success = true }))
                    : Task.FromException<OperationResult<GitLabIntegrationSuccessResponseDto>>(Failure);
            if (method.Name == nameof(IGitLabIntegrationManagementService.GetConfigAsync))
                return Task.FromException<OperationResult<IReadOnlyCollection<ProductGitIntegrationDto>>>(Failure!);
            throw new InvalidOperationException("Unexpected synthetic call");
        }
    }

    private sealed class Capture : ILogger<GitLabIntegrationsController>
    {
        public int Calls;
        public Dictionary<string, object?> Fields = new();
        public string Text = "";
        public EventId Event;
        public Exception? Exception;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;

        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Calls++;
            Fields = ((IEnumerable<KeyValuePair<string, object?>>)(object)state!).ToDictionary(x => x.Key, x => x.Value);
            Text = formatter(state, exception);
            Event = eventId;
            Exception = exception;
        }
    }
}
