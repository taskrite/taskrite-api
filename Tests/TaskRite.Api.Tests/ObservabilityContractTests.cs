using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Infrastructure.Common.Middleware;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class ObservabilityContractTests
{
    private static readonly string RepositoryRoot = LocateRepositoryRoot();

    [Fact]
    public async Task CorrelationIdMiddleware_GeneratesAndReturnsCorrelationId_WhenHeaderIsMissing()
    {
        var logger = new CapturingLogger<CorrelationIdMiddleware>();
        var middleware = new CorrelationIdMiddleware(_ => Task.CompletedTask, logger);
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);
        await context.Response.StartAsync();

        Assert.True(context.Response.Headers.ContainsKey(CorrelationIdMiddleware.HeaderName));
        Assert.False(string.IsNullOrWhiteSpace(context.TraceIdentifier));
        Assert.Equal(context.TraceIdentifier, context.Response.Headers[CorrelationIdMiddleware.HeaderName]);
    }

    [Fact]
    public async Task CorrelationIdMiddleware_DoesNotReflectClientControlledCorrelationId()
    {
        const string correlationId = "support-case-123_ABC";
        var logger = new CapturingLogger<CorrelationIdMiddleware>();
        var middleware = new CorrelationIdMiddleware(_ => Task.CompletedTask, logger);
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        context.Request.Headers[CorrelationIdMiddleware.HeaderName] = correlationId;

        await middleware.InvokeAsync(context);
        await context.Response.StartAsync();

        Assert.NotEqual(correlationId, context.TraceIdentifier);
        Assert.NotEqual(correlationId, context.Response.Headers[CorrelationIdMiddleware.HeaderName].ToString());
    }

    [Fact]
    public async Task CorrelationIdMiddleware_RejectsUnsafeIncomingCorrelationId()
    {
        var logger = new CapturingLogger<CorrelationIdMiddleware>();
        var middleware = new CorrelationIdMiddleware(_ => Task.CompletedTask, logger);
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        context.Request.Headers[CorrelationIdMiddleware.HeaderName] = new string('x', CorrelationIdMiddleware.MaxCorrelationIdLength + 1);

        await middleware.InvokeAsync(context);
        await context.Response.StartAsync();

        Assert.NotEqual(context.Request.Headers[CorrelationIdMiddleware.HeaderName].ToString(), context.TraceIdentifier);
        Assert.True(CorrelationIdMiddleware.IsSafeCorrelationId(context.TraceIdentifier));
    }

    [Fact]
    public void ApiPipeline_RegistersCorrelationBeforeErrorAndSlowRequestMiddleware()
    {
        var text = ReadSource("Extensions", "PipelineExtensions.cs");

        Assert.True(
            text.IndexOf("UseMiddleware<CorrelationIdMiddleware>", StringComparison.Ordinal) <
            text.IndexOf("UseMiddleware<AdminErrorEventCaptureMiddleware>", StringComparison.Ordinal));
        Assert.True(
            text.IndexOf("UseMiddleware<CorrelationIdMiddleware>", StringComparison.Ordinal) <
            text.IndexOf("UseMiddleware<SlowRequestLoggingMiddleware>", StringComparison.Ordinal));
        Assert.Contains("ResponseWriter = HealthCheckResponseWriter.WriteMinimalJsonAsync", text);
    }

    [Fact]
    public void SlowRequestLogging_DoesNotLogQueryStringOrHeaders()
    {
        var text = ReadSource("src", "TaskRite.Api.Infrastructure", "Common", "Middleware", "SlowRequestLoggingMiddleware.cs");

        Assert.DoesNotContain("QueryString", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Headers", text, StringComparison.Ordinal);
        Assert.Contains("CorrelationId={CorrelationId}", text);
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

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
        }
    }

    private sealed class NullScope : IDisposable
    {
        public static readonly NullScope Instance = new();

        public void Dispose()
        {
        }
    }
}
