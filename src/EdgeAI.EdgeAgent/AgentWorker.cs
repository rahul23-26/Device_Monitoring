using System.Text.Json;
using EdgeAI.EdgeAgent.Background;
using EdgeAI.EdgeAgent.Commands;
using EdgeAI.EdgeAgent.Configuration;
using EdgeAI.EdgeAgent.Deployment;
using EdgeAI.EdgeAgent.Identity;
using EdgeAI.EdgeAgent.Inference;
using EdgeAI.EdgeAgent.Platform;
using EdgeAI.EdgeAgent.Problems;
using EdgeAI.EdgeAgent.Simulation;
using EdgeAI.EdgeAgent.Telemetry;
using EdgeAI.EdgeAgent.Training;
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
    ProblemUploader problems,
    WindowsEventLog eventLog,
    SelfHealer healer,
    ReadingUploader readingUploader,
    AutoTrainer trainer,
    AgentState state,
    IHostApplicationLifetime lifetime,
    ILogger<AgentWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var o = options.Value;
        logger.LogInformation("EdgeAI agent {Version} starting: device {DeviceCode} ({Class}), data {Data}, runtime {Runtime}{Supervised}", AgentState.AgentVersion, o.DeviceCode, o.DeviceClassCode, o.DataDirectory, o.InferenceRuntime,
            Environment.GetEnvironmentVariable("EDGEAGENT_SUPERVISED") == "1" ? ", in the background under the supervisor" : string.Empty);
        // A crash before this start, a damaged buffer: reported as soon as the platform can be reached.
        healer.ReportStart();
        // Watched from the start: a device that cannot reach the platform yet (still enrolling) must stop on request too.
        var stopWatch = Guard("stop", StopWatchAsync(stoppingToken));
        try
        {
            await enrollment.EnsureEnrolledAsync(stoppingToken);
        }
        catch (InvalidOperationException ex)
        {
            logger.LogCritical("Cannot start: {Error}", ex.Message);
            Environment.ExitCode = AgentProcess.ExitCannotStart;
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
            Guard("problems", problems.RunAsync(stoppingToken)),
            Guard("eventlog", eventLog.RunAsync(stoppingToken)),
            Guard("selfhealing", healer.RunAsync(stoppingToken)),
            Guard("training-readings", readingUploader.RunAsync(stoppingToken)),
            Guard("training", trainer.RunAsync(stoppingToken)),
            stopWatch,
        };
        await Task.WhenAll(tasks);
    }

    /// <summary>start-agent.cmd /stop (edgeai-agent --stop) leaves data/stop.request: the agent ends normally, and its supervisor with it.</summary>
    private async Task StopWatchAsync(CancellationToken ct)
    {
        var file = AgentProcess.StopFile(options.Value.DataDirectory);
        while (!ct.IsCancellationRequested)
        {
            if (File.Exists(file))
            {
                logger.LogInformation("Stop requested ({File}); the agent stops", file);
                lifetime.StopApplication();
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(2), ct);
        }
    }

    private async Task SampleLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var sample = sampler.Sample();
            buffer.Enqueue(BufferKind.DeviceSample, sample.SampleId, JsonSerializer.SerializeToUtf8Bytes(sample, AgentJsonContext.Default.DeviceSample));
            try
            {
                await healer.ObserveAsync(sample, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Load check failed: {Error}", ex.Message);
            }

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

                    healer.PlatformAnswered();
                    await enrollment.RenewCertificateIfNeededAsync(ct);
                }
                catch (Exception ex) when (ex is HttpRequestException or PlatformApiException or TaskCanceledException && !ct.IsCancellationRequested)
                {
                    logger.LogDebug("Heartbeat failed: {Error}", ex.Message);
                    healer.PlatformFailed(ex);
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
            // Not a normal end: the supervisor starts the agent again and reports the crash.
            Environment.ExitCode = AgentProcess.ExitFailed;
            lifetime.StopApplication();
        }
    }
}
