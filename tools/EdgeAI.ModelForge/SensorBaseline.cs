namespace EdgeAI.ModelForge;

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

            // Edges between the 1st and 99th percentile: rare extremes fall into the outer bins instead of leaving near-empty ones.
            var sorted = values.Order().ToArray();
            var low = sorted[samples / 100];
            var high = sorted[samples - (samples / 100) - 1];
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
            result[features[f]] = new Feature(Math.Round(mean, 4), Math.Round(Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / (samples - 1)), 4), Math.Round(sorted[0], 4), Math.Round(sorted[^1], 4), edges, counts);
        }

        return result;
    }
}
