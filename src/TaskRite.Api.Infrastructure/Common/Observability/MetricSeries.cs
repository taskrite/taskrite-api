namespace TaskRite.Api.Infrastructure.Common.Observability;

/// <summary>Identifies one time series: a metric name with its labels, compared by their sorted text.</summary>
internal sealed record MetricKey(string Name, IReadOnlyDictionary<string, string> Labels, string LabelText)
{
    public bool Equals(MetricKey? other) => other is not null && Name == other.Name && LabelText == other.LabelText;
    public override int GetHashCode() => HashCode.Combine(Name, LabelText);

    internal static MetricKey Create(string name, IReadOnlyDictionary<string, string> labels)
    {
        var sorted = labels
            .OrderBy(label => label.Key, StringComparer.Ordinal)
            .ToDictionary(label => label.Key, label => label.Value, StringComparer.Ordinal);
        return new MetricKey(name, sorted, string.Join(",", sorted.Select(label => label.Key + "=" + label.Value)));
    }
}

internal sealed class DurationAggregate
{
    private readonly object _lock = new();
    private long _count;
    private double _sum;

    internal void Record(double durationMs)
    {
        lock (_lock)
        {
            _count++;
            _sum += durationMs;
        }
    }

    internal (long Count, double Sum) Snapshot()
    {
        lock (_lock)
            return (_count, _sum);
    }
}

/// <summary>Cumulative duration buckets in milliseconds; the last one has no upper bound.</summary>
internal sealed class Histogram
{
    internal static readonly double[] UpperBounds = [1, 5, 10, 25, 50, 100, 250, 500, 1000, 2500, 5000, 10000, 30000, 60000];

    private readonly object _lock = new();
    private readonly long[] _buckets = new long[UpperBounds.Length + 1];
    private long _count;
    private double _sum;

    internal void Record(double value)
    {
        lock (_lock)
        {
            _count++;
            _sum += value;
            for (var i = 0; i < UpperBounds.Length; i++)
                if (value <= UpperBounds[i])
                    _buckets[i]++;
            _buckets[^1]++;
        }
    }

    internal (long Count, double Sum, long[] Buckets) Snapshot()
    {
        lock (_lock)
            return (_count, _sum, (long[])_buckets.Clone());
    }
}
