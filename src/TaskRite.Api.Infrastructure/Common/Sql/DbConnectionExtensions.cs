using System.Data;
using System.Data.Common;

namespace TaskRite.Api.Infrastructure.Common.Sql;

public static class DbConnectionExtensions
{
    /// <summary>
    /// Starts a transaction that decides on what it has read and must not lose to a concurrent one. SQL Server runs it
    /// as Serializable, where every read keeps its lock. PostgreSQL runs it as Read Committed: its Serializable never
    /// waits but fails one of the transactions. There the statements take their locks themselves, with
    /// <see cref="SqlDialect.ForUpdate"/> on the rows they decide on and <see cref="DatabaseLocks"/> for missing ones.
    /// </summary>
    public static ValueTask<DbTransaction> BeginLockingTransactionAsync(this DbConnection connection, CancellationToken ct = default)
        => connection.BeginTransactionAsync(
            connection.Dialect().Provider == DatabaseProvider.PostgreSql ? IsolationLevel.ReadCommitted : IsolationLevel.Serializable, ct);

    public static DbCommand CreateCommand(this DbConnection connection, string sql, DbTransaction? transaction = null)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        return command;
    }

    public static DbParameter AddParameter(this DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
        return parameter;
    }
}
