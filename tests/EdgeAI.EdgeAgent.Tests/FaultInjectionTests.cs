using EdgeAI.EdgeAgent.Simulation;
using EdgeAI.Shared.Agent;

namespace EdgeAI.EdgeAgent.Tests;

public sealed class FaultInjectionTests
{
    [Fact]
    public async Task Simulated_disconnect_ends_by_itself()
    {
        using var faults = new FaultInjection();
        faults.Apply(new SimulationSwitches(Disconnected: true, CpuSpike: false, 0, 0, 0, DisconnectSeconds: 5)); // shortest allowed
        Assert.True(faults.Disconnected);

        await Task.Delay(5300);

        // Without this the device could never receive the command that reconnects it.
        Assert.False(faults.Disconnected);
    }
}
