using System.Text.Json;
using EdgeAI.EdgeAgent.Commands;
using EdgeAI.EdgeAgent.Configuration;
using EdgeAI.EdgeAgent.Deployment;
using EdgeAI.EdgeAgent.Identity;
using EdgeAI.EdgeAgent.Inference;
using EdgeAI.EdgeAgent.Platform;
using EdgeAI.EdgeAgent.Simulation;
using EdgeAI.EdgeAgent.Telemetry;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EdgeAI.EdgeAgent;

/// <summary>Orchestrates the agent: enrol, restore the active model, then run MQTT, the target poll, inference, uploads, resource sampling and heartbeats concurrently.</summary>
public sealed class AgentWorker(
    IOptions<AgentOptions> options,
    EnrollmentService enrollment,
    DeploymentExecutor executor,
    MqttConnection mqtt,
    HttpCommandPoller poller,
    TargetPoller targetPoller,
    CommandDispatcher dispatcher,
    InferencePipeline pipeline,
    TelemetryUploader uploader,
    ResourceSampler sampler,
    SqliteBuffer buffer,
    PlatformApiClient api,
    FaultInjection faults,
    AgentState state,
    IHostApplicationLifetime lifetime,
    ILogger<AgentWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var o = options.Value;
        logger.LogInformation("EdgeAI agent {Version} starting: device {DeviceCode} ({Class}), data {Data}, runtime {Runtime}", AgentState.AgentVersion, o.DeviceCode, o.DeviceClassCode, o.DataDirectory, o.InferenceRuntime);
        try
        {
            await enrollment.EnsureEnrolledAsync(stoppingToken);
        }
        catch (InvalidOperationException ex)
        {
            logger.LogCritical("Cannot start: {Error}", ex.Message);
            lifetime.StopApplication();
            return;
        }

        executor.RestoreActiveModel();
        buffer.MaxMb = state.Configuration.BufferMaxMb;
        faults.Apply(state.Configuration.Simulation);

        var tasks = new[]
        {
            Guard("mqtt", mqtt.RunAsync((payload, ct) => dispatcher.HandleAsync(payload, ct), stoppingToken)),
            Guard("commands", poller.RunAsync(stoppingToken)),
            Guard("target", targetPoller.RunAsync(stoppingToken)),
            Guard("inference", pipeline.RunAsync(stoppingToken)),
            Guard("uploader", uploader.RunAsync(stoppingToken)),
            Guard("sampler", SampleLoopAsync(stoppingToken)),
            Guard("heartbeat", HeartbeatLoopAsync(stoppingToken)),
        };
        await Task.WhenAll(tasks);
    }

    private async Task SampleLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var sample = sampler.Sample();
            buffer.Enqueue(BufferKind.DeviceSample, sample.SampleId, JsonSerializer.SerializeToUtf8Bytes(sample, AgentJsonContext.Default.DeviceSample));
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(5, state.Configuration.ResourceSampleIntervalSeconds)), ct);
        }
    }

    private static readonly Lazy<RuntimeInfo?> Runtime = new(Inference.OnnxInProcessRuntime.Describe);

    private async Task HeartbeatLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (!faults.Disconnected)
            {
                try
                {
                    var heartbeat = new Heartbeat(AgentState.AgentVersion, state.UptimeSeconds, state.CurrentVersionId, buffer.Count(), DateTimeOffset.UtcNow,
                        AgentServices.SelectSource(options.Value, state), faults.Snapshot.Any, Runtime.Value);
                    if (!await mqtt.TryPublishHeartbeatAsync(heartbeat, ct))
                    {
                        await api.HeartbeatAsync(heartbeat, ct);
                    }

                    await enrollment.RenewCertificateIfNeededAsync(ct);
                }
                catch (Exception ex) when (ex is HttpRequestException or PlatformApiException or TaskCanceledException && !ct.IsCancellationRequested)
                {
                    logger.LogDebug("Heartbeat failed: {Error}", ex.Message);
                }
            }

            await Task.Delay(TimeSpan.FromSeconds(Math.Max(5, state.Configuration.HeartbeatIntervalSeconds)), ct);
        }
    }

    private async Task Guard(string name, Task task)
    {
        try
        {
            await task;
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
        catch (Exception ex)
        {
            logger.LogCritical(ex, "Agent loop {Name} crashed; stopping", name);
            lifetime.StopApplication();
        }
    }
}
