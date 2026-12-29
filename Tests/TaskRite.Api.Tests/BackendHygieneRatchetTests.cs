using System.Text.RegularExpressions;
using Xunit;

namespace TaskRite.Api.Tests;

// Ratchet guards: existing debt is counted, new debt fails the build. When you remove some, lower the
// baseline in the same change so the improvement cannot silently regress.
public sealed class BackendHygieneRatchetTests
{
    // Every catch-all is either a service boundary that maps to OperationResult, a best-effort realtime
    // broadcast, or a worker loop that must survive one failed cycle. New ones need the same justification.
    private const int CatchAllBlocks = 132;
    private const int LargestSourceFileLines = 658;

    private static readonly string RepositoryRoot = LocateRepositoryRoot();

    private static readonly string[] NonProductionDirectories =
        ["bin", "obj", "Tests", "artifacts", "audit", "Backups", "test-infrastructure", ".claude", "docs", "scripts", "wwwroot", "uploads"];

    [Fact]
    public void Root_infrastructure_does_not_come_back()
    {
        var folder = Path.Combine(RepositoryRoot, "Infrastructure");
        var files = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories) : [];
        Assert.True(files.Length == 0, "Add new services to src/TaskRite.Api.Infrastructure, not to the web project.");
    }

    [Fact]
    public void Services_publish_realtime_events_through_IRealtimeNotifier()
    {
        var offenders = ProductionSources()
            .Where(file => !Path.GetRelativePath(RepositoryRoot, file).StartsWith("Hubs", StringComparison.Ordinal))
            .Where(file => File.ReadAllText(file).Contains("IHubContext<GeneralHub>", StringComparison.Ordinal))
            .Select(file => Path.GetRelativePath(RepositoryRoot, file))
            .ToArray();
        Assert.Empty(offenders);
    }

    [Fact]
    public void Controllers_and_the_hub_do_not_open_sql_connections()
    {
        var offenders = Directory.GetFiles(Path.Combine(RepositoryRoot, "Controllers"), "*.cs", SearchOption.AllDirectories)
            .Concat(Directory.GetFiles(Path.Combine(RepositoryRoot, "Hubs"), "GeneralHub*.cs"))
            .Where(file => Regex.IsMatch(File.ReadAllText(file), @"\bSqlConnection\b|^using Dapper;", RegexOptions.Multiline))
            .Select(file => Path.GetRelativePath(RepositoryRoot, file))
            .ToArray();
        Assert.Empty(offenders);
    }

    [Fact]
    public void Catch_all_blocks_do_not_grow()
    {
        var count = ProductionSources().Sum(file => Regex.Matches(File.ReadAllText(file), @"catch\s*\(\s*(?:System\.)?Exception\b").Count);
        Assert.True(count <= CatchAllBlocks, $"Found {count} catch (Exception) blocks (baseline {CatchAllBlocks}). Catch the specific exception instead.");
    }

    [Fact]
    public void Source_files_do_not_grow_past_the_largest_one()
    {
        var largest = ProductionSources()
            .Select(file => (file, lines: File.ReadLines(file).Count()))
            .MaxBy(entry => entry.lines);
        Assert.True(largest.lines <= LargestSourceFileLines,
            $"{Path.GetRelativePath(RepositoryRoot, largest.file)} has {largest.lines} lines (limit {LargestSourceFileLines}). Split it into partial or feature files.");
    }

    private static IEnumerable<string> ProductionSources() =>
        Directory.GetFiles(RepositoryRoot, "*.cs", SearchOption.AllDirectories)
            .Where(file => !Path.GetRelativePath(RepositoryRoot, file)
                .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(segment => NonProductionDirectories.Contains(segment, StringComparer.OrdinalIgnoreCase)));

    private static string LocateRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "TaskRite.Api.sln")))
                return directory.FullName;
        throw new DirectoryNotFoundException("TaskRite.Api.sln was not found above the test output directory.");
    }
}
