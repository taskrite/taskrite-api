using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace TaskRite.Api.Infrastructure.Common.Observability;

// Allowlisted numeric diagnostics only. Never pass the exception object/message to a logger.
public static class SafeFailureDiagnostics
{
    public static void Write(ILogger logger, LogLevel level, EventId eventId, Exception failure,
        string operation, string? traceId = null)
    {
        SqlException? sql = null;
        var current = failure;
        for (var depth = 0; current != null && depth < 8; depth++, current = current.InnerException)
        {
            if (current is SqlException candidate)
                sql ??= candidate;
        }
        logger.Log(level, eventId,
            "Operation failed. Operation={Operation}, ExceptionType={ExceptionType}, SqlErrorNumber={SqlErrorNumber}, SqlState={SqlState}, SqlClass={SqlClass}, SqlLineNumber={SqlLineNumber}, TraceId={TraceId}. No credential, query or message content logged.",
            operation, failure.GetType().Name, sql?.Number, sql?.State, sql?.Class, sql?.LineNumber, traceId);
    }
}
