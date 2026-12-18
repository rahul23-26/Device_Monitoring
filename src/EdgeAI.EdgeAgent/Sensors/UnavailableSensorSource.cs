using System.Runtime.CompilerServices;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Logging;

namespace EdgeAI.EdgeAgent.Sensors;

/// <summary>
/// Stands in for a source that cannot be opened with the present settings. It delivers nothing: the agent must never
/// replace missing sensor data with generated data.
/// </summary>
public sealed class UnavailableSensorSource(string name, string reason, ILogger logger) : ISensorSource
{
    private static readonly TimeSpan Reminder = TimeSpan.FromMinutes(5);

    public string Name => name;

    public async IAsyncEnumerable<SensorSample> ReadAsync([EnumeratorCancellation] CancellationToken ct)
    {
        while (true)
        {
            logger.LogError("No sensor data: source '{Source}' is configured, but {Reason}", name, reason);
            await Task.Delay(Reminder, ct);
        }
#pragma warning disable CS0162 // makes this method an iterator
        yield break;
#pragma warning restore CS0162
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
