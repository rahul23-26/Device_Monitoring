namespace EdgeAI.Shared.Training;

/// <summary>
/// Reference statistics of the agent's simulated sensor signal (SimulatedSensorSource without drift or anomalies),
/// used as the training baseline of the demo models. A test in EdgeAI.EdgeAgent.Tests keeps the two in step.
/// </summary>
public static class SensorBaseline
{
    public sealed record Feature(double Mean, double Std, double Min, double Max, double[] HistogramEdges, long[] HistogramCounts);

    private const int RateHz = 10;

    public static Dictionary<string, Feature> Create(IReadOnlyList<string> features, int samples = 50_000, int bins = 10, int seed = 2026)
    {
        ArgumentNullException.ThrowIfNull(features);
        var rnd = new Random(seed);
        var result = new Dictionary<string, Feature>(StringComparer.Ordinal);
        for (var f = 0; f < features.Count; f++)
        {
            var values = new double[samples];
            for (var tick = 0; tick < samples; tick++)
            {
                var phase = (tick + 1) / (double)RateHz;
                var noise = 0.25 * Math.Sqrt(-2.0 * Math.Log(1.0 - rnd.NextDouble())) * Math.Cos(2.0 * Math.PI * rnd.NextDouble());
                values[tick] = (0.3 * Math.Sin((phase * (0.2 + (f * 0.05))) + f)) + noise;
            }

            result[features[f]] = FromValues(values, bins);
        }

        return result;
    }

    /// <summary>Baseline of real training samples (one entry per feature, in the order of the CSV columns).</summary>
    public static Dictionary<string, Feature> FromSamples(IReadOnlyList<string> features, IReadOnlyList<double[]> rows, int bins = 10)
    {
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(rows);
        var result = new Dictionary<string, Feature>(StringComparer.Ordinal);
        for (var f = 0; f < features.Count; f++)
        {
            result[features[f]] = FromValues(rows.Select(r => r[f]).ToArray(), bins);
        }

        return result;
    }

    public static Feature FromValues(double[] values, int bins = 10)
    {
        ArgumentNullException.ThrowIfNull(values);
        var samples = values.Length;
        // Edges between the 1st and 99th percentile: rare extremes fall into the outer bins instead of leaving near-empty ones.
        var sorted = values.Order().ToArray();
        var low = sorted[samples / 100];
        var high = sorted[samples - (samples / 100) - 1];
        if (high <= low)
        {
            // A constant feature still needs distinct edges: spread them around the value.
            var pad = Math.Max(1e-3, Math.Abs(low) * 0.01);
            low -= pad;
            high += pad;
        }

        var edges = Enumerable.Range(0, bins + 1).Select(i => Math.Round(low + ((high - low) * i / bins), 4)).ToArray();
        var counts = new long[bins];
        foreach (var value in values)
        {
            var bin = 0;
            while (bin < bins - 1 && value >= edges[bin + 1])
            {
                bin++;
            }

            counts[bin]++;
        }

        var mean = values.Average();
        var std = samples > 1 ? Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / (samples - 1)) : 0;
        return new Feature(Math.Round(mean, 4), Math.Round(std, 4), Math.Round(sorted[0], 4), Math.Round(sorted[^1], 4), edges, counts);
    }
}
