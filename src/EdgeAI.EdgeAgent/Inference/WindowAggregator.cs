using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Manifest;

namespace EdgeAI.EdgeAgent.Inference;

/// <summary>
/// Accumulates one telemetry window: counts, latency quantiles, per-feature statistics with histogram counts on
/// the manifest's baseline edges (for PSI on the server), top anomalies and error samples. Raw bytes are the
/// JSON size of the sensor samples consumed, which is what would have been shipped without edge inference.
/// </summary>
public sealed class WindowAggregator
{
    private readonly Guid _modelVersionId;
    private readonly IReadOnlyDictionary<string, FeatureBaseline>? _baseline;
    private readonly List<double> _latencies = [];
    private readonly Dictionary<string, FeatureAccumulator> _features = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Message, int Count)> _errors = new(StringComparer.Ordinal);
    private readonly List<AnomalySample> _anomalies = [];
    private int _success;
    private int _failure;
    private int _anomalyCount;
    private long _rawBytes;

    public WindowAggregator(Guid modelVersionId, DateTimeOffset windowStart, IReadOnlyDictionary<string, FeatureBaseline>? baseline, string? dataSource = null)
    {
        DataSource = dataSource;
        _modelVersionId = modelVersionId;
        WindowStart = windowStart;
        _baseline = baseline;
    }

    public DateTimeOffset WindowStart { get; }

    public string? DataSource { get; private set; }

    /// <summary>A fault switch changed at least one result, so the whole window no longer describes the real input.</summary>
    public void MarkSimulated() => DataSource = SensorSources.Simulated;

    public int Count => _success + _failure;

    public void RecordSuccess(SensorSample sample, double latencyMs, double score, bool isAnomaly, long rawBytes)
    {
        ArgumentNullException.ThrowIfNull(sample);
        _success++;
        _latencies.Add(latencyMs);
        _rawBytes += rawBytes;
        foreach (var (name, value) in sample.Features)
        {
            if (!_features.TryGetValue(name, out var acc))
            {
                acc = new FeatureAccumulator(_baseline is not null && _baseline.TryGetValue(name, out var b) ? b.HistogramEdges : null);
                _features[name] = acc;
            }

            acc.Add(value);
        }

        if (isAnomaly)
        {
            _anomalyCount++;
            if (_anomalies.Count < 50)
            {
                _anomalies.Add(new AnomalySample(sample.Ts, score));
            }
        }
    }

    public void RecordFailure(string code, string message, long rawBytes)
    {
        _failure++;
        _rawBytes += rawBytes;
        _errors[code] = _errors.TryGetValue(code, out var e) ? (e.Message, e.Count + 1) : (message, 1);
    }

    public InferenceWindow Complete(DateTimeOffset windowEnd)
    {
        var sorted = _latencies.OrderBy(l => l).ToArray();
        var window = new InferenceWindow(
            Guid.CreateVersion7(),
            _modelVersionId,
            WindowStart,
            windowEnd,
            Count,
            _success,
            _failure,
            _anomalyCount,
            sorted.Length == 0 ? 0 : (float)sorted.Average(),
            Quantile(sorted, 0.50),
            Quantile(sorted, 0.95),
            sorted.Length == 0 ? 0 : (float)sorted[^1],
            _rawBytes,
            0,
            _features.Count == 0 ? null : _features.ToDictionary(f => f.Key, f => f.Value.ToStats(), StringComparer.Ordinal),
            _errors.Count == 0 ? null : _errors.Select(e => new ErrorSample(e.Key, e.Value.Message, e.Value.Count)).ToList(),
            _anomalies.Count == 0 ? null : _anomalies.OrderByDescending(a => a.Score).Take(10).ToList(),
            DataSource);

        // Uploaded bytes = the serialised window itself (the only thing that leaves the device for this window).
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(window, AgentJsonContext.Default.InferenceWindow).LongLength;
        return window with { BytesUploaded = bytes };
    }

    internal static float Quantile(double[] sorted, double q)
    {
        if (sorted.Length == 0)
        {
            return 0;
        }

        var position = (sorted.Length - 1) * q;
        var lower = (int)Math.Floor(position);
        var upper = (int)Math.Ceiling(position);
        var fraction = position - lower;
        return (float)(sorted[lower] + ((sorted[upper] - sorted[lower]) * fraction));
    }

    private sealed class FeatureAccumulator(IReadOnlyList<double>? edges)
    {
        private readonly long[] _bins = edges is null ? [] : new long[Math.Max(0, edges.Count - 1)];
        private int _count;
        private double _mean;
        private double _m2;
        private double _min = double.PositiveInfinity;
        private double _max = double.NegativeInfinity;

        public void Add(double value)
        {
            _count++;
            var delta = value - _mean;
            _mean += delta / _count;
            _m2 += delta * (value - _mean);
            _min = Math.Min(_min, value);
            _max = Math.Max(_max, value);
            if (edges is not null && _bins.Length > 0)
            {
                // Values outside the baseline range fall into the first/last bin (open-ended), as PSI implementations do.
                var bin = 0;
                while (bin < _bins.Length - 1 && value >= edges[bin + 1])
                {
                    bin++;
                }

                _bins[bin]++;
            }
        }

        public FeatureStats ToStats() => new(_count, _mean, _count > 1 ? Math.Sqrt(_m2 / (_count - 1)) : 0, _min, _max, _bins);
    }
}
