using EdgeAI.Shared.Agent;

namespace EdgeAI.EdgeAgent.Sensors;

/// <summary>Produces sensor samples (feature vectors) for the inference pipeline.</summary>
public interface ISensorSource : IAsyncDisposable
{
    string Name { get; }

    IAsyncEnumerable<SensorSample> ReadAsync(CancellationToken ct);
}
