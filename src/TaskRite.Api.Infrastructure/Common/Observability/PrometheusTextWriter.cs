using System.Globalization;
using System.Text;

namespace TaskRite.Api.Infrastructure.Common.Observability;

/// <summary>Writes samples in the Prometheus text exposition format.</summary>
internal sealed class PrometheusTextWriter
{
    private static readonly Dictionary<string, string> NoLabels = [];
    private readonly StringBuilder _text = new();

    internal void Line(string line) => _text.AppendLine(line);

    internal void Sample(string name, IFormattable value) => Sample(name, NoLabels, value);

    internal void Sample(string name, IReadOnlyDictionary<string, string> labels, IFormattable value)
    {
        _text.Append(name);
        AppendLabels(labels);
        _text.Append(' ').AppendLine(value.ToString(null, CultureInfo.InvariantCulture));
    }

    public override string ToString() => _text.ToString();

    private void AppendLabels(IReadOnlyDictionary<string, string> labels)
    {
        if (labels.Count == 0)
            return;
        var pairs = labels
            .OrderBy(label => label.Key, StringComparer.Ordinal)
            .Select(label => label.Key + "=\"" + label.Value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"");
        _text.Append('{').AppendJoin(',', pairs).Append('}');
    }
}
