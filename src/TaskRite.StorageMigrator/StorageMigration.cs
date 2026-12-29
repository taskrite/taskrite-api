using Dapper;
using System.Data.Common;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using TaskRite.Api.Application.Cdn;
using TaskRite.Api.Infrastructure.Cdn;
using TaskRite.Api.Infrastructure.Common.Sql;

namespace TaskRite.StorageMigrator;

/// <summary>
/// Moves files from local storage to R2 in separate operator steps: inventory, copy, verify, cutover and, when
/// needed, rollback. No step deletes a file.
/// </summary>
internal sealed class StorageMigration
{
    private static readonly string[] Commands = ["inventory", "copy", "verify", "cutover", "rollback"];

    private readonly DbConnection _connection;
    private readonly MigrationSources _sources;
    private readonly PrivateStorageMigrationEngine _engine;

    private StorageMigration(DbConnection connection, MigrationSources sources, PrivateStorageMigrationEngine engine)
    {
        _connection = connection;
        _sources = sources;
        _engine = engine;
    }

    private sealed class Row
    {
        public string EntityId { get; set; } = "";
        public string Source { get; set; } = "";
    }

    public static async Task RunAsync(string[] args)
    {
        if (args.Length == 0 || args[0] == "--help")
        {
            Console.WriteLine("inventory|copy|verify|cutover|rollback --manifest <private-json-path> [--execute]. Explicit backend environment required. No cleanup command.");
            return;
        }
        if (args.Length is not (3 or 4) || args[1] != "--manifest" || (args.Length == 4 && args[3] != "--execute") || !Commands.Contains(args[0]))
            throw new ArgumentException();

        var command = args[0];
        var execute = args.Length == 4;
        var config = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var connectionString = config["TASKRITE_STORAGE_MIGRATION_SQL"];
        var root = config["FileStorage:RootPath"];
        if (string.IsNullOrWhiteSpace(connectionString) || string.IsNullOrWhiteSpace(root) || !Path.IsPathRooted(root))
            throw new InvalidOperationException("Explicit SQL and persistent root required.");
        if (execute && config["TASKRITE_STORAGE_MIGRATION_ALLOW_WRITE"] != "I_APPROVE_PRIVATE_COPY")
            throw new InvalidOperationException("Explicit write approval required.");
        if (command == "inventory" && execute)
            throw new ArgumentException("Inventory is read-only.");

        using var r2 = new DeferredR2Storage(config);
        var sources = new MigrationSources(new PrivateStorageRouter(config, new EnvironmentRoot(root), r2));
        await using var connection = new TaskRiteDatabase(TaskRiteDatabase.ProviderOf(config), connectionString).CreateConnection();
        await connection.OpenAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromHours(2));
        var migration = new StorageMigration(connection, sources, new PrivateStorageMigrationEngine(r2));
        var path = Path.GetFullPath(args[2]);
        if (command == "inventory")
            await migration.TakeInventoryAsync(path, deadline.Token);
        else
            await migration.RunStepAsync(command, execute, path, deadline.Token);
    }

    internal static string InventorySql(ReferenceColumn column)
        => $"SELECT CAST({column.Id} AS varchar(64)) AS EntityId,{column.Ref} AS Source FROM dbo.{column.Table} WHERE NULLIF({column.Ref},'') IS NOT NULL";

    private async Task TakeInventoryAsync(string path, CancellationToken token)
    {
        if (File.Exists(path))
            throw new IOException("Refusing to overwrite inventory.");

        var manifest = new Manifest(Guid.NewGuid(), DateTime.UtcNow, []);
        foreach (var (area, column) in ReferenceColumn.ByArea)
        {
            var rows = await _connection.QueryAsync<Row>(new CommandDefinition(
                InventorySql(column),
                cancellationToken: token));
            foreach (var row in rows)
            {
                if (!PrivateObjectKey.IsReference(row.Source))
                    manifest.Items.Add(await DescribeAsync(area, row, token));
            }
        }

        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        await JsonSerializer.SerializeAsync(output, manifest, cancellationToken: token);
        Console.WriteLine($"Inventory: {manifest.Items.Count} records; {manifest.Items.Count(i => i.Error != null)} missing/unsupported. Sources unchanged.");
    }

    private async Task<Item> DescribeAsync(string area, Row row, CancellationToken token)
    {
        try
        {
            await using var input = await _sources.OpenAsync(area, row.Source, token);
            if (input.Length > CdnUploadPolicy.MaximumFileBytes)
                throw new InvalidOperationException("Source exceeds bounded migration limit.");
            var hash = await MigrationSources.HashAsync(input, token);
            var extension = area == "logos" && row.Source.StartsWith("data:")
                ? PrivateImageData.Decode(row.Source).Extension
                : Path.GetExtension(row.Source).ToLowerInvariant();
            return new Item(area, row.EntityId, row.Source, extension, input.Length, hash, null);
        }
        catch (Exception error) when (error is IOException or ArgumentException or InvalidOperationException)
        {
            return new Item(area, row.EntityId, row.Source, ".bin", 0, "", error.GetType().Name);
        }
    }

    private async Task RunStepAsync(string command, bool execute, string path, CancellationToken token)
    {
        await using var file = File.OpenRead(path);
        var manifest = await JsonSerializer.DeserializeAsync<Manifest>(file, cancellationToken: token) ?? throw new IOException();
        if (manifest.Items.Any(i => i.Error != null) || manifest.Items.Select(i => (i.Area, i.EntityId)).Distinct().Count() != manifest.Items.Count)
            throw new InvalidOperationException("Inventory must be complete and unique.");
        if (!execute)
        {
            Console.WriteLine($"Dry-run {command}: {manifest.Items.Count} items. No R2 calls, SQL writes or cutover. Repeat with --execute and explicit operator environment.");
            return;
        }

        // Migration ledger is additive schema 0033. Never create schema automatically.
        var receipts = (await _connection.QueryAsync<Receipt>(new CommandDefinition(
            "SELECT * FROM dbo.PrivateStorageMigration WHERE RunId=@RunId", new { manifest.RunId }, cancellationToken: token)))
            .ToDictionary(r => (r.Area, r.EntityId));
        switch (command)
        {
            case "copy":
                await CopyAsync(manifest, receipts, token);
                break;
            case "verify":
                await CheckLedgerAsync(command, manifest, receipts, token);
                await _connection.ExecuteAsync(new CommandDefinition(
                    "UPDATE dbo.PrivateStorageMigration SET VerifiedAtUtc=SYSUTCDATETIME() WHERE RunId=@RunId",
                    new { manifest.RunId }, cancellationToken: token));
                break;
            default:
                await CheckLedgerAsync(command, manifest, receipts, token);
                await new ReferenceSwitch(_connection, isRollback: command == "rollback").RunAsync(manifest, receipts, token);
                break;
        }
        Console.WriteLine($"{command} completed for run {manifest.RunId}. No source or R2 object deleted.");
    }

    /// <summary>Verifies every object before the first SQL change; one failed verification prevents all cutover.</summary>
    private async Task CheckLedgerAsync(string command, Manifest manifest, Dictionary<(string, string), Receipt> receipts, CancellationToken token)
    {
        if (receipts.Count != manifest.Items.Count)
            throw new InvalidOperationException("Incomplete copy ledger.");
        foreach (var item in manifest.Items)
        {
            var receipt = receipts[(item.Area, item.EntityId)];
            if (receipt.OriginalReference != item.Source || receipt.FileSize != item.Size || receipt.ContentSha256 != item.Sha256)
                throw new InvalidOperationException("Manifest/ledger mismatch.");
            if (command != "rollback")
                await VerifyCopyAsync(item.Area, receipt, token);
            if (command != "verify")
                await EnsureOriginalUnchangedAsync(item, token);
        }
    }

    private Task VerifyCopyAsync(string area, Receipt receipt, CancellationToken token)
        => _engine.VerifyAsync(area, new VerifiedObjectCopy(receipt.NewReference, receipt.FileSize, receipt.ContentSha256), token);

    private async Task EnsureOriginalUnchangedAsync(Item item, CancellationToken token)
    {
        await using var original = await _sources.OpenAsync(item.Area, item.Source, token);
        if (original.Length != item.Size || await MigrationSources.HashAsync(original, token) != item.Sha256)
            throw new IOException("Original source changed or unavailable; refusing switch.");
    }

    /// <summary>Copies what the ledger does not list yet, so an interrupted run can be repeated.</summary>
    private async Task CopyAsync(Manifest manifest, Dictionary<(string, string), Receipt> receipts, CancellationToken token)
    {
        foreach (var item in manifest.Items)
        {
            if (receipts.TryGetValue((item.Area, item.EntityId), out var earlier))
            {
                if (earlier.OriginalReference != item.Source || earlier.ContentSha256 != item.Sha256)
                    throw new InvalidOperationException("Copy ledger conflict.");
                await VerifyCopyAsync(item.Area, earlier, token);
                continue;
            }

            await using var source = await _sources.OpenAsync(item.Area, item.Source, token);
            if (source.Length != item.Size)
                throw new IOException("Source changed.");
            if (await MigrationSources.HashAsync(source, token) != item.Sha256)
                throw new IOException("Source changed.");
            source.Position = 0;
            var copy = await _engine.CopyAndVerifyAsync(item.Area, item.EntityId, source, item.Extension, token);
            await _connection.ExecuteAsync(new CommandDefinition(
                "INSERT INTO dbo.PrivateStorageMigration(RunId,Area,EntityId,OriginalReference,NewReference,ContentSha256,FileSize,VerifiedAtUtc) VALUES(@RunId,@Area,@EntityId,@Source,@Reference,@Sha256,@Size,SYSUTCDATETIME())",
                new { manifest.RunId, item.Area, item.EntityId, item.Source, copy.Reference, copy.Sha256, copy.Size },
                cancellationToken: token));
        }
    }
}
