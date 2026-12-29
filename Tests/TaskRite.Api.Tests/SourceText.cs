using Xunit;

namespace TaskRite.Api.Tests;

/// <summary>Assertions for tests that check source code: whitespace and line breaks do not matter.</summary>
internal static class SourceText
{
    public static void Contains(string expected, string source) =>
        Assert.Contains(Compact(expected), Compact(source), StringComparison.Ordinal);

    public static void DoesNotContain(string unexpected, string source) =>
        Assert.DoesNotContain(Compact(unexpected), Compact(source), StringComparison.Ordinal);

    public static string Compact(string text) => string.Concat(text.Where(character => !char.IsWhiteSpace(character)));
}
