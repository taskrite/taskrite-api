using System.Data.Common;
using Dapper;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.StorageMigrator;

/// <summary>
/// Points the database at the copies, or back at the originals, in one transaction.
/// A maintenance window is required. Conditional updates refuse concurrent entity edits.
/// </summary>
internal sealed class ReferenceSwitch(DbConnection connection, bool isRollback)
{
    public async Task RunAsync(Manifest manifest, Dictionary<(string, string), Receipt> receipts, CancellationToken token)
    {
        await using var transaction = await connection.BeginTransactionAsync(token);
        try
        {
            foreach (var item in manifest.Items)
            {
                var receipt = receipts[(item.Area, item.EntityId)];
                var column = ReferenceColumn.ByArea[item.Area];
                var usesCopy = receipt.SwitchedAtUtc != null && receipt.RolledBackAtUtc == null;
                if (usesCopy != isRollback)
                    continue;

                if (item.Area == "avatars")
                    await SwitchAvatarAsync(item, receipt, transaction, token);
                else
                    await SwitchColumnAsync(column, item, receipt, transaction, token);
                await RecordAsync(manifest.RunId, item, transaction, token);
            }
            await transaction.CommitAsync(CancellationToken.None);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>Logical avatar URLs stay unchanged; only the private mapping is added or removed.</summary>
    private async Task SwitchAvatarAsync(Item item, Receipt receipt, DbTransaction transaction, CancellationToken token)
    {
        var d = connection.Dialect();
        var currentAvatar = await connection.ExecuteScalarAsync<string?>(new CommandDefinition(
            $"SELECT AvatarUrl FROM dbo.User_Profiles{d.Hint("UPDLOCK,HOLDLOCK")}WHERE User_ID=CAST(@EntityId AS int){d.ForUpdate()}",
            new { item.EntityId }, transaction, cancellationToken: token));
        if (currentAvatar != item.Source)
            throw new InvalidOperationException("Avatar changed; refusing switch.");

        var change = isRollback
            ? new CommandDefinition(
                "DELETE FROM dbo.PrivateAvatarObjects WHERE PublicPath=@Source AND StorageReference=@NewReference",
                new { item.Source, receipt.NewReference }, transaction, cancellationToken: token)
            : new CommandDefinition(
                "INSERT INTO dbo.PrivateAvatarObjects(PublicPath,UserId,StorageReference) VALUES(@Source,CAST(@EntityId AS int),@NewReference)",
                new { item.Source, item.EntityId, receipt.NewReference }, transaction, cancellationToken: token);
        if (await connection.ExecuteAsync(change) != 1)
            throw new InvalidOperationException("Avatar mapping changed; refusing switch.");
    }

    private async Task SwitchColumnAsync(ReferenceColumn column, Item item, Receipt receipt, DbTransaction transaction, CancellationToken token)
    {
        var expected = isRollback ? receipt.NewReference : item.Source;
        var target = isRollback ? item.Source : receipt.NewReference;
        var affected = await connection.ExecuteAsync(new CommandDefinition(
            $"UPDATE dbo.{column.Table} SET {column.Ref}=@target WHERE {column.Id}=CAST(@EntityId AS int) AND {column.Ref}=@expected",
            new { target, item.EntityId, expected }, transaction, cancellationToken: token));
        if (affected != 1)
            throw new InvalidOperationException("Entity changed; refusing cutover/rollback.");
    }

    private Task RecordAsync(Guid runId, Item item, DbTransaction transaction, CancellationToken token)
        => connection.ExecuteAsync(new CommandDefinition(
            isRollback
                ? "UPDATE dbo.PrivateStorageMigration SET RolledBackAtUtc=SYSUTCDATETIME() WHERE RunId=@RunId AND Area=@Area AND EntityId=@EntityId"
                : "UPDATE dbo.PrivateStorageMigration SET SwitchedAtUtc=SYSUTCDATETIME(),RolledBackAtUtc=NULL WHERE RunId=@RunId AND Area=@Area AND EntityId=@EntityId",
            new { RunId = runId, item.Area, item.EntityId }, transaction, cancellationToken: token));
}
