using Dapper;
using TaskRite.Api.Application.GitLabIntegrations;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.Api.Infrastructure.GitLabIntegrations;

// No endpoint or background scheduling: only the separately invoked operator tool uses this store.
public interface IGitLabTokenBackfillStore
{
    Task<IReadOnlyList<ProductGitIntegrationRecord>> ReadPageAsync(int afterId, int size, CancellationToken ct);
    Task<bool> CompareExchangeAsync(ProductGitIntegrationRecord original, string ciphertext, CancellationToken ct);
}

public sealed class SqlGitLabTokenBackfillStore(TaskRiteDatabase database) : IGitLabTokenBackfillStore
{
    public async Task<IReadOnlyList<ProductGitIntegrationRecord>> ReadPageAsync(int afterId, int size, CancellationToken ct)
    {
        await using var db = database.CreateConnection();
        return (await db.QueryAsync<ProductGitIntegrationRecord>(new CommandDefinition($@"
            SELECT {database.Dialect.Top("@Size")} Id, ProductId, BaseUrl, PersonalAccessToken, TokenProtectionVersion, TokenRowVersion
            FROM dbo.Product_Git_Integrations
            WHERE Provider = 'gitlab' AND Id > @AfterId
              AND (NULLIF(PersonalAccessToken, '') IS NOT NULL OR TokenProtectionVersion IS NOT NULL)
            ORDER BY Id{database.Dialect.Limit("@Size")}", new { AfterId = afterId, Size = size }, commandTimeout: 30, cancellationToken: ct))).ToList();
    }

    public async Task<bool> CompareExchangeAsync(ProductGitIntegrationRecord original, string ciphertext, CancellationToken ct)
    {
        await using var db = database.CreateConnection();
        // A single atomic statement is the transaction boundary. Every concurrent change, including
        // metadata edits, token replacement and deletion, invalidates this rowversion snapshot.
        var affected = await db.ExecuteAsync(new CommandDefinition(@"
            UPDATE dbo.Product_Git_Integrations SET PersonalAccessToken = @Ciphertext, TokenProtectionVersion = 3
            WHERE Id = @Id AND ProductId = @ProductId AND Provider = 'gitlab' AND TokenRowVersion = @Revision",
            new { original.Id, original.ProductId, Revision = original.TokenRowVersion, Ciphertext = ciphertext },
            commandTimeout: 30, cancellationToken: ct));
        return affected == 1;
    }
}

public sealed record GitLabBackfillResult(int Scanned, int Current, int Pending, int Updated, int Conflicts, int Failed)
{
    public bool Complete => Pending == 0 && Conflicts == 0 && Failed == 0;
}

public sealed class GitLabTokenBackfill(IGitLabTokenProtector protector, IGitLabTokenBackfillStore store)
{
    public async Task<GitLabBackfillResult> RunAsync(bool apply, int batchSize = 50, CancellationToken ct = default)
    {
        if (batchSize is < 1 or > 200)
            throw new ArgumentOutOfRangeException(nameof(batchSize));
        int scanned = 0, current = 0, pending = 0, updated = 0, conflicts = 0, failed = 0, after = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            // Connection errors abort the run; previously committed records remain restartable.
            var page = await store.ReadPageAsync(after, batchSize, ct);
            if (page.Count == 0)
                break;
            foreach (var row in page)
            {
                ct.ThrowIfCancellationRequested();
                after = row.Id;
                scanned++;
                try
                {
                    var plaintext = protector.Unprotect(row.PersonalAccessToken, row.ProductId, row.Id, row.BaseUrl, row.TokenProtectionVersion);
                    if (row.TokenProtectionVersion == 3 && protector.IsCurrent(row.PersonalAccessToken))
                    {
                        current++; // Unprotect above verifies tag, scope and key even for an already migrated row.
                        continue;
                    }
                    if (!apply)
                    {
                        pending++;
                        continue;
                    }

                    var ciphertext = protector.Protect(plaintext, row.ProductId, row.Id, row.BaseUrl);
                    var roundtrip = protector.Unprotect(ciphertext, row.ProductId, row.Id, row.BaseUrl, 3);
                    if (!string.Equals(plaintext, roundtrip, StringComparison.Ordinal))
                        throw new InvalidOperationException("GitLab credential roundtrip verification failed.");
                    if (await store.CompareExchangeAsync(row, ciphertext, ct))
                        updated++;
                    else
                        conflicts++;
                }
                catch (OperationCanceledException) { throw; }
                catch
                {
                    // Never emit exception details, token, ciphertext, origin or connection string.
                    // A failed CAS/SQL statement cannot replace the old credential.
                    failed++;
                }
            }
        }
        return new(scanned, current, pending, updated, conflicts, failed);
    }
}
