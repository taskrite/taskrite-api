using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Npgsql;

namespace TaskRite.Api.Infrastructure.Common.Sql.PostgreSql;

/// <summary>
/// An Npgsql connection that behaves like the SQL Server one where queries and models depend on it: 0/1 columns are
/// read and written as bool, points in time as <see cref="DateTimeOffset"/>, and tables are found in the dbo schema.
/// </summary>
internal sealed class PostgreSqlConnection : DbConnection
{
    private readonly NpgsqlConnection _inner;

    public PostgreSqlConnection(string connectionString) => _inner = new NpgsqlConnection(Complete(connectionString));

    public NpgsqlConnection Inner => _inner;

    private static string Complete(string connectionString) => new NpgsqlConnectionStringBuilder(connectionString)
    {
        SearchPath = "dbo",
        Timezone = "UTC"
    }.ConnectionString;

    [AllowNull]
    public override string ConnectionString
    {
        get => _inner.ConnectionString;
        set => _inner.ConnectionString = Complete(value ?? "");
    }

    public override string Database => _inner.Database;
    public override string DataSource => _inner.DataSource;
    public override string ServerVersion => _inner.ServerVersion;
    public override int ConnectionTimeout => _inner.ConnectionTimeout;
    public override ConnectionState State => _inner.State;
    public override bool CanCreateBatch => false;

    public override void Open() => _inner.Open();
    public override Task OpenAsync(CancellationToken cancellationToken) => _inner.OpenAsync(cancellationToken);
    public override void Close() => _inner.Close();
    public override Task CloseAsync() => _inner.CloseAsync();
    public override void ChangeDatabase(string databaseName) => _inner.ChangeDatabase(databaseName);

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
        => new PostgreSqlTransaction(this, _inner.BeginTransaction(isolationLevel));

    protected override async ValueTask<DbTransaction> BeginDbTransactionAsync(IsolationLevel isolationLevel, CancellationToken cancellationToken)
        => new PostgreSqlTransaction(this, await _inner.BeginTransactionAsync(isolationLevel, cancellationToken));

    protected override DbCommand CreateDbCommand() => new PostgreSqlCommand(this, _inner.CreateCommand());

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _inner.Dispose();
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        await _inner.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}
