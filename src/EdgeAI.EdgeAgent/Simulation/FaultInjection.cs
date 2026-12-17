using EdgeAI.Shared.Agent;

namespace EdgeAI.EdgeAgent.Simulation;

/// <summary>
/// Demo fault-injection switches, set through ConfigCommand.simulation. Read by the uploader and MQTT client
/// (disconnect), the pipeline (inference error rate) and the sensor source (drift, anomaly rate).
/// </summary>
public sealed class FaultInjection : IDisposable
{
    private readonly object _lock = new();
    private SimulationSwitches _switches = new(false, false, 0, 0, 0);
    private CancellationTokenSource? _cpuSpike;
    private DateTimeOffset _reconnectAt;

    public SimulationSwitches Snapshot => _switches;

    public bool Disconnected => _switches.Disconnected && DateTimeOffset.UtcNow < _reconnectAt;

    public void Apply(SimulationSwitches? switches)
    {
        var next = switches ?? new SimulationSwitches(false, false, 0, 0, 0);
        lock (_lock)
        {
            _reconnectAt = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(next.DisconnectSeconds, 5, 3600));
            _switches = next;
            if (next.CpuSpike && _cpuSpike is null)
            {
                _cpuSpike = new CancellationTokenSource();
                var token = _cpuSpike.Token;
                for (var i = 0; i < Environment.ProcessorCount; i++)
                {
                    new Thread(() => BurnCpu(token)) { IsBackground = true, Name = "edgeai-cpu-spike" }.Start();
                }
            }
            else if (!next.CpuSpike && _cpuSpike is not null)
            {
                _cpuSpike.Cancel();
                _cpuSpike.Dispose();
                _cpuSpike = null;
            }
        }
    }

    private static void BurnCpu(CancellationToken token)
    {
        var x = 0.0;
        while (!token.IsCancellationRequested)
        {
            x += Math.Sqrt(x + 1);
        }
    }

    public void Dispose()
    {
        _cpuSpike?.Cancel();
        _cpuSpike?.Dispose();
    }
}
