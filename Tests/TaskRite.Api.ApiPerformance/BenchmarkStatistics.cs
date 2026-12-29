namespace TaskRite.Performance;

public static class BenchmarkStatistics
{
    public static double Percentile(IEnumerable<double> samples, double percentile)
    {
        if (!double.IsFinite(percentile) || percentile <= 0 || percentile > 1)
            throw new ArgumentOutOfRangeException(nameof(percentile));
        var sorted = samples.Order().ToArray();
        if (sorted.Length == 0 || sorted.Any(x => !double.IsFinite(x) || x < 0))
            throw new ArgumentException("Finite, nonnegative samples required.");
        return sorted[(int)Math.Ceiling(percentile * sorted.Length) - 1];
    }
}
