using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class ArchitectureBoundaryTests
{
    private static readonly string RepositoryRoot = LocateRepositoryRoot();

    [Fact]
    public void ApplicationProject_HasNoProjectReferences()
    {
        var project = LoadProject("src", "TaskRite.Api.Application", "TaskRite.Api.Application.csproj");

        Assert.Empty(GetProjectReferences(project));
    }

    [Fact]
    public void InfrastructureProject_ReferencesOnlyApplication()
    {
        var project = LoadProject("src", "TaskRite.Api.Infrastructure", "TaskRite.Api.Infrastructure.csproj");
        var references = GetProjectReferences(project);

        Assert.Equal(new[] { "TaskRite.Api.Application.csproj" }, references);
    }

    [Fact]
    public void ApiProject_ReferencesApplicationAndInfrastructure()
    {
        var project = LoadProject("TaskRite.Api.csproj");
        var references = GetProjectReferences(project);

        Assert.Contains("TaskRite.Api.Application.csproj", references);
        Assert.Contains("TaskRite.Api.Infrastructure.csproj", references);
    }

    [Fact]
    public void NewLayerProjects_DoNotUseForbiddenFrameworkReferences()
    {
        var violations = Directory
            .EnumerateFiles(Path.Combine(RepositoryRoot, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .SelectMany(GetForbiddenUsages)
            .ToArray();

        Assert.Empty(violations);
    }

    [Fact]
    public void ProductionCode_DoesNotUseSilentFailurePatterns()
    {
        var violations = Directory
            .EnumerateFiles(RepositoryRoot, "*.cs", SearchOption.AllDirectories)
            .Where(IsProductionSourceFile)
            .SelectMany(GetSilentFailurePatternViolations)
            .ToArray();

        Assert.Empty(violations);
    }

    [Fact]
    public void SupportTicketApplicationSlice_DoesNotDependOnApiServices()
    {
        var violations = Directory
            .EnumerateFiles(Path.Combine(RepositoryRoot, "src", "TaskRite.Api.Application", "SupportTickets"), "*.cs", SearchOption.AllDirectories)
            .Where(file => File.ReadAllText(file).Contains("TaskRite.Api.Services", StringComparison.Ordinal))
            .Select(file => Path.GetRelativePath(RepositoryRoot, file))
            .ToArray();

        Assert.Empty(violations);
    }

    [Fact]
    public void HostProject_HasNoDataOrHelperFolders()
    {
        // Data access and services belong to TaskRite.Api.Infrastructure, contracts and models to TaskRite.Api.Application.
        var sources = new[] { "Data", "Helpers", "Application", "Infrastructure", "Services" }
            .Select(folder => Path.Combine(RepositoryRoot, folder))
            .Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories));

        Assert.Empty(sources);
    }

    private static bool IsProductionSourceFile(string file)
    {
        var relativePath = Path.GetRelativePath(RepositoryRoot, file);
        var segments = relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return !segments.Any(segment => segment.Equals("bin", StringComparison.OrdinalIgnoreCase)
            || segment.Equals("obj", StringComparison.OrdinalIgnoreCase)
            || segment.Equals("Tests", StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<string> GetSilentFailurePatternViolations(string file)
    {
        var relativePath = Path.GetRelativePath(RepositoryRoot, file);
        var text = File.ReadAllText(file);

        if (Regex.IsMatch(text, @"catch\s*\{\s*\}"))
        {
            yield return $"{relativePath} contains an empty catch block.";
        }

        if (text.Contains("Task.Run(", StringComparison.Ordinal))
        {
            yield return $"{relativePath} uses Task.Run directly; route background work through a hosted service or queue.";
        }

        if (text.Contains("throw new Exception", StringComparison.Ordinal))
        {
            yield return $"{relativePath} throws the generic Exception type.";
        }
    }

    private static IEnumerable<string> GetForbiddenUsages(string file)
    {
        var relativePath = Path.GetRelativePath(RepositoryRoot, file);
        var text = File.ReadAllText(file);

        if (relativePath.StartsWith(Path.Combine("src", "TaskRite.Api.Application"), StringComparison.OrdinalIgnoreCase))
        {
            foreach (var forbidden in new[] { "Microsoft.AspNetCore.Mvc", "TaskRite.Api.Infrastructure", "TaskRite.Api.Infrastructure", "Microsoft.Data.SqlClient", "Dapper" })
            {
                if (text.Contains(forbidden, StringComparison.Ordinal))
                {
                    yield return $"{relativePath} uses forbidden Application dependency '{forbidden}'.";
                }
            }
        }

        if (relativePath.StartsWith(Path.Combine("src", "TaskRite.Api.Infrastructure"), StringComparison.OrdinalIgnoreCase))
        {
            foreach (var forbidden in new[] { "TaskRite.Api.Controllers", "ControllerBase", "TaskRite.Api.Services" })
            {
                if (text.Contains(forbidden, StringComparison.Ordinal))
                {
                    yield return $"{relativePath} uses forbidden Infrastructure dependency '{forbidden}'.";
                }
            }
        }
    }

    private static XDocument LoadProject(params string[] segments)
    {
        return XDocument.Load(Path.Combine(new[] { RepositoryRoot }.Concat(segments).ToArray()));
    }

    private static string[] GetProjectReferences(XDocument project)
    {
        return project
            .Descendants("ProjectReference")
            .Select(reference => Path.GetFileName((reference.Attribute("Include")?.Value ?? string.Empty).Replace('\\', '/')))
            .Where(fileName => !string.IsNullOrWhiteSpace(fileName))
            .OrderBy(fileName => fileName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string LocateRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "TaskRite.Api.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate TaskRite.Api.sln from the test output directory.");
    }
}
