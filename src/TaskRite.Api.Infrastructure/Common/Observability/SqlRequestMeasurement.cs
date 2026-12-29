using System.Diagnostics;

namespace TaskRite.Api.Infrastructure.Common.Observability;

/// <summary>Adds up the SQL work of one HTTP request and writes it to the request trace.</summary>
public sealed class SqlRequestMeasurement : IDisposable
{
    private static readonly AsyncLocal<SqlRequestMeasurement?> Ambient = new();
    internal static SqlRequestMeasurement? Current => Ambient.Value;
    private readonly SqlRequestMeasurement? _parent = Ambient.Value;
    private readonly Activity? _activity = Activity.Current;
    private readonly object _lock = new();
    private bool _closed;
    private long _commands, _opens, _errors;
    private double _commandMs, _openMs;
    internal SqlRequestMeasurement() => Ambient.Value = this;
    internal void Record(bool command, double duration, bool error)
    {
        lock (_lock)
        {
            if (_closed)
                return;
            if (command)
            {
                _commands++;
                _commandMs += duration;
            }
            else
            {
                _opens++;
                _openMs += duration;
            }

            if (error)
                _errors++;
        }
    }
    public void Dispose()
    {
        lock (_lock)
        {
            if (_closed)
                return;
            _closed = true;
            // Tags live on the existing request trace, never metric labels or customer logs.
            _activity?.SetTag("taskrite.sql.command.count", _commands);
            _activity?.SetTag("taskrite.sql.command.duration_ms", _commandMs);
            _activity?.SetTag("taskrite.sql.connection_open.count", _opens);
            _activity?.SetTag("taskrite.sql.connection_open.duration_ms", _openMs);
            _activity?.SetTag("taskrite.sql.error.count", _errors);
        }
        Ambient.Value = _parent;
    }
}
