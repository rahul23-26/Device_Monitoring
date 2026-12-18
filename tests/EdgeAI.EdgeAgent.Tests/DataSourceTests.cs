using System.Runtime.CompilerServices;
using System.Text.Json;
using EdgeAI.EdgeAgent.Deployment;
using EdgeAI.EdgeAgent.Inference;
using EdgeAI.EdgeAgent.Sensors;
using EdgeAI.EdgeAgent.Simulation;
using EdgeAI.EdgeAgent.Telemetry;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace EdgeAI.EdgeAgent.Tests;

/// <summary>Where a device's data comes from: chosen explicitly, never replaced by generated data, and written on every window.</summary>
public sealed class DataSourceTests : IDisposable
{
    private readonly AgentTestKit _kit = new();

    public void Dispose() => _kit.Dispose();

    [Theory]
    [InlineData(null, null, "system", typeof(SystemSensorSource))] // a new device measures
    [InlineData(null, "simulated", "simulated", typeof(SimulatedSensorSource))] // only when the platform says so
    [InlineData("System", "simulated", "system", typeof(SystemSensorSource))] // the device's own setting wins
    [InlineData("serial", null, "serial", typeof(UnavailableSensorSource))] // unknown: nothing, not generated data
    [InlineData("mqtt", null, "mqtt", typeof(UnavailableSensorSource))] // no sensor broker configured
    public async Task Source_is_chosen_explicitly_and_an_unusable_one_delivers_nothing(string? onDevice, string? fromPlatform, string reported, Type expected)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Agent:DeviceCode"] = "gw-001",
            ["Agent:ApiBaseUrl"] = "https://platform.example",
            ["Agent:DataDirectory"] = _kit.Root,
            ["Agent:SensorSource"] = onDevice,
            ["Agent:MqttHost"] = "broker.example", // the platform's broker, with TLS: never used as a sensor broker
        });
        builder.Services.AddEdgeAgent(builder.Configuration);
        using var host = builder.Build();
        var state = host.Services.GetRequiredService<AgentState>();
        if (fromPlatform is not null)
        {
            state.Configuration = state.Configuration with { SensorSource = fromPlatform };
        }

        await using var source = host.Services.GetRequiredService<Func<ISensorSource>>()();
        Assert.IsType(expected, source);
        Assert.Equal(reported, source.Name);
        Assert.Equal(reported, AgentServices.SelectSource(host.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Configuration.AgentOptions>>().Value, state));

        if (source is UnavailableSensorSource)
        {
            using var wait = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            var samples = 0;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await foreach (var _ in source.ReadAsync(wait.Token))
                {
                    samples++;
                }
            });
            Assert.Equal(0, samples);
        }
    }

    [Fact]
    public async Task Windows_carry_their_source_and_count_as_simulated_while_a_fault_switch_is_on()
    {
        using var faults = new FaultInjection();
        using var buffer = new SqliteBuffer(Path.Combine(_kit.Root, "windows.db"), 16);
        var complete = AgentTestKit.FeatureNames.ToDictionary(f => f, _ => 0.1);

        var measured = await RunAsync(faults, buffer, "system", Enumerable.Repeat(complete, 20));
        Assert.Equal(("system", 20, 20, 0), (measured.DataSource, measured.InferenceCount, measured.SuccessCount, measured.FailureCount));

        faults.Apply(new SimulationSwitches(false, false, InferenceErrorRate: 0, FeatureDrift: 0, AnomalyRate: 0.5));
        var disturbed = await RunAsync(faults, buffer, "system", Enumerable.Repeat(complete, 20));
        Assert.Equal(SensorSources.Simulated, disturbed.DataSource);
        faults.Apply(null);

        // A sensor that does not deliver what the model needs gives failures, not results computed from zeros.
        var incomplete = complete.Where(f => f.Key != AgentTestKit.FeatureNames[3]).ToDictionary();
        var missing = await RunAsync(faults, buffer, "mqtt", Enumerable.Repeat(incomplete, 5));
        Assert.Equal(("mqtt", 5, 0, 5), (missing.DataSource, missing.InferenceCount, missing.SuccessCount, missing.FailureCount));
        Assert.Equal("missing_feature", Assert.Single(missing.ErrorSamples!).Code);
        Assert.Contains(AgentTestKit.FeatureNames[3], missing.ErrorSamples![0].Message, StringComparison.Ordinal);
    }

    /// <summary>Runs the real pipeline with a real model over the given samples and returns the one window it wrote.</summary>
    private async Task<InferenceWindow> RunAsync(FaultInjection faults, SqliteBuffer buffer, string sourceName, IEnumerable<Dictionary<string, double>> samples)
    {
        var package = _kit.BuildPackage();
        var path = Path.Combine(_kit.Root, $"{Guid.NewGuid():N}.edgepkg");
        File.WriteAllBytes(path, package.Bytes);
        var store = new ModelStore(_kit.Options.ModelsDirectory, NullLogger<ModelStore>.Instance);
        var state = new AgentState();
        state.SetActiveModel(store.Install(package.Manifest.VersionId, path));
        var pipeline = new InferencePipeline(() => new OnnxInProcessRuntime(), () => new ListSource(sourceName, samples), store, state, buffer, faults, _kit.OptionsWrapper, NullLogger<InferencePipeline>.Instance);

        await pipeline.RunAsync(CancellationToken.None); // ends with the source; the open window is written then
        var item = Assert.Single(buffer.Peek(BufferKind.InferenceWindow, 10));
        buffer.Remove([item.ItemId]);
        return JsonSerializer.Deserialize(item.Payload, AgentJsonContext.Default.InferenceWindow)!;
    }

    private sealed class ListSource(string name, IEnumerable<Dictionary<string, double>> samples) : ISensorSource
    {
        public string Name => name;

        public async IAsyncEnumerable<SensorSample> ReadAsync([EnumeratorCancellation] CancellationToken ct)
        {
            foreach (var features in samples)
            {
                ct.ThrowIfCancellationRequested();
                yield return new SensorSample(DateTimeOffset.UtcNow, features);
                await Task.Yield();
            }
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
