using TaskRite.Api.Infrastructure.Common.Observability;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class MetricTextTests
{
    [Theory]
    [InlineData("/api/tasks/42?search=secret", "/api/tasks")]
    [InlineData("/api/unknown-family/42", "/other")]
    [InlineData("/health/ready", "/health")]
    [InlineData("/", "/")]
    public void Route_labels_name_only_known_families(string path, string expected)
        => Assert.Equal(expected, MetricLabelValues.Route(path));

    [Theory]
    [InlineData("OK", "success")]
    [InlineData("error", "failure")]
    [InlineData("Rate Limited", "rate_limited")]
    [InlineData(" ", "unknown")]
    public void Outcome_labels_are_normalized(string value, string expected)
        => Assert.Equal(expected, MetricLabelValues.Outcome(value));

    [Fact]
    public void Samples_have_sorted_and_escaped_labels()
    {
        var writer = new PrometheusTextWriter();

        writer.Sample("requests_total", new Dictionary<string, string> { ["b"] = "say \"hi\"", ["a"] = "1" }, 2.5);
        writer.Sample("up", 1);

        Assert.Equal(new[] { "requests_total{a=\"1\",b=\"say \\\"hi\\\"\"} 2.5", "up 1" }, writer.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
    }
}
