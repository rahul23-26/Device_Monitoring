using EdgeAI.EdgeAgent;
using EdgeAI.EdgeAgent.Commands;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace EdgeAI.EdgeAgent.Tests;

/// <summary>
/// Builds the agent with its real registrations. A cycle hidden behind a factory registration is not reported by the
/// container: it recurses until the process hangs without any log line, so resolution runs against a time limit.
/// </summary>
public sealed class CompositionTests : IDisposable
{
    private readonly string _data = Path.Combine(Path.GetTempPath(), "edgeai-composition-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Agent_object_graph_can_be_built()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Agent:DeviceCode"] = "gw-001",
            ["Agent:ApiBaseUrl"] = "https://platform.example",
            ["Agent:DataDirectory"] = _data,
        });
        builder.Services.AddEdgeAgent(builder.Configuration);
        using var host = builder.Build();

        var resolve = Task.Run(() => host.Services.GetServices<IHostedService>().OfType<AgentWorker>().Single());
        var worker = await resolve.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.NotNull(worker);
        Assert.Same(host.Services.GetRequiredService<MqttConnection>(), host.Services.GetRequiredService<ICommandChannel>());
    }

    public void Dispose()
    {
        if (Directory.Exists(_data))
        {
            Directory.Delete(_data, recursive: true);
        }
    }
}
