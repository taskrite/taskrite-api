namespace TaskRite.Api.Tests;

// Source-contract tests read a class as one text. Large classes are split into partial files
// (Name.cs plus Name.Feature.cs), so read the main file followed by its parts.
internal static class PartialSource
{
    public static string Read(string mainFile)
    {
        var directory = Path.GetDirectoryName(mainFile)!;
        var name = Path.GetFileNameWithoutExtension(mainFile);
        var parts = Directory.GetFiles(directory, name + ".*.cs").OrderBy(path => path, StringComparer.Ordinal);
        return string.Join(Environment.NewLine, new[] { mainFile }.Concat(parts).Select(File.ReadAllText));
    }
}
