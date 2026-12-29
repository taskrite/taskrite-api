using System.Data;
using System.Data.Common;
using Npgsql;

namespace TaskRite.Api.Infrastructure.Common.Sql.PostgreSql;

internal sealed class PostgreSqlTransaction(PostgreSqlConnection connection, NpgsqlTransaction inner) : DbTransaction
{
    private bool _ended;

    public NpgsqlTransaction Inner => inner;
    public override IsolationLevel IsolationLevel => inner.IsolationLevel;
    public override bool SupportsSavepoints => true;

    // Null after the end, as with SqlClient.
    protected override DbConnection? DbConnection => _ended ? null : connection;

    public override void Commit()
    {
        inner.Commit();
        _ended = true;
    }

    public override async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        await inner.CommitAsync(cancellationToken);
        _ended = true;
    }

    public override void Rollback()
    {
        inner.Rollback();
        _ended = true;
    }

    public override async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        await inner.RollbackAsync(cancellationToken);
        _ended = true;
    }

    public override void Save(string savepointName) => inner.Save(savepointName);
    public override Task SaveAsync(string savepointName, CancellationToken cancellationToken = default) => inner.SaveAsync(savepointName, cancellationToken);
    public override void Rollback(string savepointName) => inner.Rollback(savepointName);
    public override Task RollbackAsync(string savepointName, CancellationToken cancellationToken = default) => inner.RollbackAsync(savepointName, cancellationToken);
    public override void Release(string savepointName) => inner.Release(savepointName);
    public override Task ReleaseAsync(string savepointName, CancellationToken cancellationToken = default) => inner.ReleaseAsync(savepointName, cancellationToken);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            inner.Dispose();
        _ended = true;
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        await inner.DisposeAsync();
        _ended = true;
        GC.SuppressFinalize(this);
    }
}
