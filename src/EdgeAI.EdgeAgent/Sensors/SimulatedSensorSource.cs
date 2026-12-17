using System.Runtime.CompilerServices;
using EdgeAI.EdgeAgent.Simulation;
using EdgeAI.Shared.Agent;

namespace EdgeAI.EdgeAgent.Sensors;

/// <summary>
/// Deterministic synthetic industrial sensor stream (16 features: temperature, vibration x/y/z, pressure,
/// current, rpm and derived values) with injectable drift and anomaly bursts from the fault-injection switches.
/// Normal operation is a zero-mean, unit-scale signal, which the demo auto-encoder reconstructs well.
/// </summary>
public sealed class SimulatedSensorSource(FaultInjection faults, int rateHz = 10, int seed = 1) : ISensorSource
{
    public static readonly string[] FeatureNames =
    [
        "temperature", "vibration_x", "vibration_y", "vibration_z", "pressure", "current", "rpm", "humidity",
        "vib_rms", "vib_peak", "vib_kurtosis", "bearing_temp", "oil_pressure", "flow_rate", "torque", "noise_db",
    ];

    private readonly Random _rnd = new(seed);
    private readonly int _rateHz = Math.Clamp(rateHz, 1, 1000);
    private long _tick;

    public string Name => "simulated";

    public async IAsyncEnumerable<SensorSample> ReadAsync([EnumeratorCancellation] CancellationToken ct)
    {
        var period = TimeSpan.FromMilliseconds(1000.0 / _rateHz);
        while (!ct.IsCancellationRequested)
        {
            yield return Next();
            await Task.Delay(period, ct);
        }
    }

    public SensorSample Next()
    {
        _tick++;
        var s = faults.Snapshot;
        var anomaly = s.AnomalyRate > 0 && _rnd.NextDouble() < s.AnomalyRate;
        var features = new Dictionary<string, double>(FeatureNames.Length, StringComparer.Ordinal);
        var phase = _tick / (double)_rateHz;
        for (var i = 0; i < FeatureNames.Length; i++)
        {
            var signal = (0.3 * Math.Sin((phase * (0.2 + (i * 0.05))) + i)) + Gaussian(0, 0.25);
            if (anomaly)
            {
                signal += (i % 3 == 0 ? 4.0 : 2.5) * (_rnd.NextDouble() + 0.5);
            }

            features[FeatureNames[i]] = Math.Round(signal + (s.FeatureDrift * (1 + (i % 4))), 4);
        }

        return new SensorSample(DateTimeOffset.UtcNow, features);
    }

    private double Gaussian(double mean, double std)
    {
        var u1 = 1.0 - _rnd.NextDouble();
        var u2 = _rnd.NextDouble();
        return mean + (std * Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
