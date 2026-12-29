using System.Text.RegularExpressions;
using Xunit;

namespace TaskRite.Api.Tests;

/// <summary>
/// Queries run on SQL Server and PostgreSQL. Constructs only one of them knows belong into SqlDialect and its
/// neighbours, or into a branch on the provider that carries the marker comment "SQL Server only:".
/// </summary>
public class PortableSqlTests
{
    // Tools and checks for existing SQL Server installations.
    private static readonly string[] SqlServerOnlyPaths = ["/Common/Sql/", "/Common/HealthChecks/"];

    private static readonly (string Name, Regex Pattern)[] Forbidden =
    [
        ("TOP", new(@"\bSELECT\s+(DISTINCT\s+)?TOP\b")),
        ("OUTPUT", new(@"\bOUTPUT\s+(INSERTED|DELETED)\b", RegexOptions.IgnoreCase)),
        ("table hint", new(@"\bWITH\s*\(\s*(UPDLOCK|HOLDLOCK|ROWLOCK|READPAST|NOLOCK|READCOMMITTEDLOCK|SERIALIZABLE|XLOCK|TABLOCK)", RegexOptions.IgnoreCase)),
        ("system view", new(@"\bsys\.\w+")),
        ("variable", new(@"\bDECLARE\s+@")),
        ("IF block", new(@"^\s*IF\s+(NOT\s+)?(EXISTS|OBJECT_ID|COL_LENGTH|@)", RegexOptions.Multiline)),
        ("SCOPE_IDENTITY", new(@"\bSCOPE_IDENTITY\b")),
        ("CONVERT", new(@"\b(TRY_)?CONVERT\(\s*\w+")),
        ("TRY_CAST", new(@"\bTRY_CAST\(")),
        ("DATEADD", new(@"\bDATE(ADD|DIFF|DIFF_BIG|NAME|PART|FROMPARTS)\(")),
        ("OPENJSON", new(@"\bOPENJSON\(")),
        ("APPLY", new(@"\b(CROSS|OUTER)\s+APPLY\b")),
        ("MERGE", new(@"\bMERGE\s+(INTO\s+)?(dbo\.|\w+\s+WITH)")),
        ("global variable", new(@"@@\w+")),
        ("COUNT_BIG", new(@"\bCOUNT_BIG\(")),
        ("NOCOUNT", new(@"\bSET\s+NOCOUNT\b")),
        ("session context", new(@"\bsp_set_session_context\b|\bSESSION_CONTEXT\(")),
        ("application lock", new(@"\bsp_getapplock\b")),
        ("concatenation with +", new(@"(N?'[^'\r\n]*'\s*\+\s*[@\w(])|([\w)]\s*\+\s*N?'[^'\r\n]*')")),
        ("INSERT without INTO", new(@"\bINSERT\s+(?!INTO\b)(dbo\.|@|#)")),
        ("alias update", new(@"\bUPDATE\s+\w{1,12}\s+SET\b[\s\S]{0,600}?\bFROM\s+(dbo\.)?\w+\s+(AS\s+)?\w{1,12}\b")),
        ("time zone name", new(@"Turkey Standard Time'"))
    ];

    [Fact]
    public void Shared_queries_use_no_construct_of_a_single_database()
    {
        var root = RepositoryRoot();
        var findings = new[] { "src/TaskRite.Api.Infrastructure", "src/TaskRite.StorageMigrator", "Hubs", "Controllers" }
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root, folder), "*.cs", SearchOption.AllDirectories))
            .Select(path => (Path: path, Name: Path.GetRelativePath(root, path).Replace('\\', '/')))
            .Where(file => !file.Name.Contains("/obj/") && !file.Name.Contains("/bin/") && !SqlServerOnlyPaths.Any(file.Name.Contains))
            .SelectMany(file => Find(file.Name, File.ReadAllText(file.Path)))
            .ToArray();
        Assert.True(findings.Length == 0, findings.Length + " findings\n" + string.Join('\n', findings));
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "TaskRite.Api.csproj")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root was not found.");
    }

    private static IEnumerable<string> Find(string file, string source)
    {
        foreach (Match literal in StringLiteral.Matches(source))
        {
            if (!Sql.IsMatch(literal.Value) || IsMarked(source, literal.Index))
                continue;
            foreach (var (name, pattern) in Forbidden)
            {
                foreach (Match match in pattern.Matches(literal.Value))
                    yield return $"{file}:{source.AsSpan(0, literal.Index + match.Index).Count('\n') + 1} {name}";
            }
        }
    }

    /// <summary>The marker stands in a comment within the five lines above the text.</summary>
    private static bool IsMarked(string source, int index)
    {
        var start = index;
        for (var line = 0; line < 6 && start > 0; line++)
            start = source.LastIndexOf('\n', start - 1) is var previous && previous < 0 ? 0 : previous;
        return source[start..index].Contains("SQL Server only:", StringComparison.Ordinal);
    }

    private static readonly Regex StringLiteral = new("\\$*\"\"\"[\\s\\S]*?\"\"\"|\\$?@\\$?\"(?:[^\"]|\"\")*\"|\\$?\"(?:[^\"\\\\\\r\\n]|\\\\.)*\"");
    private static readonly Regex Sql = new(@"\b(SELECT|INSERT|UPDATE|DELETE|FROM|WHERE|JOIN|MERGE|SET|DECLARE|EXEC|DATEADD|CONVERT|WITH)\b");
}
