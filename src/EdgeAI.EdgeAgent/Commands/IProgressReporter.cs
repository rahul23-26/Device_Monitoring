using System.Text.Json;
using EdgeAI.EdgeAgent.Platform;
using EdgeAI.EdgeAgent.Simulation;
using EdgeAI.EdgeAgent.Telemetry;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Logging;

namespace EdgeAI.EdgeAgent.Commands;

/// <summary>Sends deployment progress to the platform: MQTT first, HTTP fallback, durable buffer when offline.</summary>
public interface IProgressReporter
{
    Task ReportAsync(DeploymentProgress progress, CancellationToken ct);
}

/// <summary>Transport-agnostic publisher used by the reporter (MQTT connection implements it; tests use an in-memory one).</summary>
public interface ICommandChannel
{
    bool IsConnected { get; }

    Task<bool> TryPublishProgressAsync(DeploymentProgress progress, CancellationToken ct);
}

public sealed class ProgressReporter(ICommandChannel channel, PlatformApiClient api, SqliteBuffer buffer, FaultInjection faults, ILogger<ProgressReporter> logger) : IProgressReporter
{
    public async Task ReportAsync(DeploymentProgress progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(progress);
        logger.LogInformation("Deployment {CampaignId} target {TargetId}: {Status} {Code} {Message}", progress.CampaignId, progress.TargetId, progress.Status, progress.ErrorCode, progress.Message);
        if (!faults.Disconnected)
        {
            if (channel.IsConnected && await channel.TryPublishProgressAsync(progress, ct))
            {
                return;
            }

            try
            {
                await api.ReportProgressAsync(progress, ct);
                return;
            }
            catch (Exception ex) when (ex is HttpRequestException or PlatformApiException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                logger.LogWarning("Progress report could not be delivered ({Error}); buffering", ex.Message);
            }
        }

        buffer.Enqueue(BufferKind.Progress, Guid.CreateVersion7(), JsonSerializer.SerializeToUtf8Bytes(progress, AgentJsonContext.Default.DeploymentProgress));
    }
}
