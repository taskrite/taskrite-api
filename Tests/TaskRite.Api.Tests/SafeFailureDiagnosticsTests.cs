using System.Reflection;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using TaskRite.Api.Infrastructure.Common.Observability;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class SafeFailureDiagnosticsTests
{
    private const string Sensitive = "synthetic-private-query-credential-mailbox";

    [Theory]
    [InlineData(207)]
    [InlineData(208)]
    [InlineData(102)]
    [InlineData(18456)]
    [InlineData(-2)]
    public void SqlNumericMetadataIsUsefulWithoutLoggingMessagesOrServerNames(int number)
    {
        var logger = new Recorder();
        SafeFailureDiagnostics.Write(logger, LogLevel.Error, new EventId(36502), SqlFailure(number), "FixtureRequest", "synthetic-trace");
        Assert.Equal(number, logger.Fields["SqlErrorNumber"]);
        Assert.Equal(42, logger.Fields["SqlLineNumber"]);
        Assert.Equal("synthetic-trace", logger.Fields["TraceId"]);
        Assert.Equal("SqlException", logger.Fields["ExceptionType"]);
        Assert.Null(logger.Exception);
        Assert.DoesNotContain(Sensitive, logger.Text);
        Assert.Equal(36502, logger.Event.Id);
        Assert.Equal(LogLevel.Error, logger.Level);
    }

    [Fact]
    public void WrappedSqlFailureRetainsNumericDiagnosticsWithoutWrapperMessage()
    {
        var logger = new Recorder();
        SafeFailureDiagnostics.Write(logger, LogLevel.Warning, new EventId(36501), new InvalidOperationException(Sensitive, SqlFailure(207)), "inbound");
        Assert.Equal(207, logger.Fields["SqlErrorNumber"]);
        Assert.Equal("InvalidOperationException", logger.Fields["ExceptionType"]);
        Assert.Null(logger.Exception);
        Assert.DoesNotContain(Sensitive, logger.Text);
    }

    [Theory]
    [InlineData("inbound")]
    [InlineData("outbound")]
    [InlineData("health")]
    [InlineData("metrics")]
    public void WorkerFailureDoesNotLeakArbitraryExceptionData(string direction)
    {
        var logger = new Recorder();
        var failure = new InvalidOperationException(Sensitive);
        failure.Data["secret"] = Sensitive;
        SafeFailureDiagnostics.Write(logger, LogLevel.Warning, new EventId(36501), failure, direction);
        Assert.Equal(direction, logger.Fields["Operation"]);
        Assert.Null(logger.Fields["SqlErrorNumber"]);
        Assert.Null(logger.Exception);
        Assert.DoesNotContain(Sensitive, logger.Text);
    }

    // Synthetic SqlClient errors via private constructors; no connection/socket/SQL is opened.
    private static SqlException SqlFailure(int number)
    {
        var constructor = typeof(SqlError).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).OrderBy(c => c.GetParameters().Length).First();
        var args = constructor.GetParameters().Select(p => p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray();
        args[0] = number;
        args[1] = (byte)1;
        args[2] = (byte)16;
        args[3] = Sensitive;
        args[4] = Sensitive;
        args[5] = Sensitive;
        args[6] = 42;
        var error = (SqlError)constructor.Invoke(args);
        var errors = (SqlErrorCollection)Activator.CreateInstance(typeof(SqlErrorCollection), true)!;
        typeof(SqlErrorCollection).GetMethod("Add", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(errors, [error]);
        var factory = typeof(SqlException)
            .GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
            .Where(m => m.Name == "CreateException" && m.GetParameters()[0].ParameterType == typeof(SqlErrorCollection))
            .OrderBy(m => m.GetParameters().Length)
            .First();
        var values = factory.GetParameters().Select(p => p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray();
        values[0] = errors;
        values[1] = "synthetic";
        return (SqlException)factory.Invoke(null, values)!;
    }

    private sealed class Recorder : ILogger
    {
        public Dictionary<string, object?> Fields = new();
        public string Text = "";
        public Exception? Exception;
        public EventId Event;
        public LogLevel Level;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;

        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Fields = ((IEnumerable<KeyValuePair<string, object?>>)(object)state!).ToDictionary(p => p.Key, p => p.Value);
            Text = formatter(state, exception);
            Exception = exception;
            Event = eventId;
            Level = level;
        }
    }
}
