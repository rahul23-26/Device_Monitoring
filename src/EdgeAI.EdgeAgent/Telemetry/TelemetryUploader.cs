using System.Text.Json;
using EdgeAI.EdgeAgent.Commands;
using EdgeAI.EdgeAgent.Platform;
using EdgeAI.EdgeAgent.Simulation;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Logging;

namespace EdgeAI.EdgeAgent.Telemetry;

/// <summary>
/// Drains the buffer oldest-first in pages (200 windows, 200 samples, progress one by one) with idempotent
/// requests, over the broker session when there is one and over HTTPS otherwise; nothing is deleted locally until
/// the platform acknowledged it. Backs off while the platform is
/// unreachable and resumes automatically when connectivity returns.
/// </summary>
public sealed class TelemetryUploader(PlatformApiClient api, ICommandChannel broker, SqliteBuffer buffer, FaultInjection faults, AgentState state, ILogger<TelemetryUploader> logger)
{
    public const int PageSize = 200;

    private int _consecutiveFailures;

    public DateTimeOffset? LastSuccessfulUpload { get; private set; }

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var interval = TimeSpan.FromSeconds(Math.Max(1, state.Configuration.UploadIntervalSeconds));
            if (faults.Disconnected)
            {
                await Task.Delay(interval, ct);
                continue;
            }

            var ok = await DrainOnceAsync(ct);
            var delay = ok ? interval : TimeSpan.FromSeconds(Math.Min(300, interval.TotalSeconds * Math.Pow(2, Math.Min(6, _consecutiveFailures))));
            await Task.Delay(delay, ct);
        }
    }

    /// <summary>One pass over all queues. Returns false when the platform could not be reached.</summary>
    public async Task<bool> DrainOnceAsync(CancellationToken ct)
    {
        try
        {
            await UploadProgressAsync(ct);
            await UploadWindowsAsync(ct);
            await UploadSamplesAsync(ct);
            _consecutiveFailures = 0;
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or PlatformApiException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            _consecutiveFailures++;
            logger.LogWarning("Upload failed ({Error}); {Buffered} item(s) buffered, failure #{Failures}", ex.Message, buffer.Count(), _consecutiveFailures);
            return false;
        }
    }

    private async Task UploadWindowsAsync(CancellationToken ct)
    {
        while (true)
        {
            var page = buffer.Peek(BufferKind.InferenceWindow, PageSize);
            if (page.Count == 0)
            {
                return;
            }

            var windows = new List<InferenceWindow>(page.Count);
            var corrupt = new List<Guid>();
            foreach (var item in page)
            {
                var window = TryDeserialize(item.Payload, AgentJsonContext.Default.InferenceWindow);
                if (window is null)
                {
                    corrupt.Add(item.ItemId);
                }
                else
                {
                    windows.Add(window);
                }
            }

            if (corrupt.Count > 0)
            {
                buffer.Remove(corrupt);
            }

            if (windows.Count == 0)
            {
                continue;
            }

            buffer.MarkAttempt(windows.Select(w => w.BatchId));
            var batch = new InferenceTelemetryBatch(windows);
            var ack = await broker.TryUploadAsync(batch, ct) ?? await api.UploadInferenceAsync(batch, Guid.CreateVersion7(), ct);
            var settled = Settle(ack);
            LastSuccessfulUpload = DateTimeOffset.UtcNow;
            logger.LogInformation("Uploaded {Count} window(s): {Stored} stored, {Duplicates} duplicate(s); {Remaining} left", windows.Count, ack.Stored, ack.Duplicates, buffer.Count(BufferKind.InferenceWindow));
            if (settled < windows.Count)
            {
                logger.LogWarning("{Count} window(s) were not accepted and will be retried", windows.Count - settled);
                return;
            }
        }
    }

    private async Task UploadSamplesAsync(CancellationToken ct)
    {
        while (true)
        {
            var page = buffer.Peek(BufferKind.DeviceSample, PageSize);
            if (page.Count == 0)
            {
                return;
            }

            var samples = page.Select(p => TryDeserialize(p.Payload, AgentJsonContext.Default.DeviceSample)).Where(s => s is not null).Select(s => s!).ToList();
            var corrupt = page.Where(p => samples.All(s => s.SampleId != p.ItemId)).Select(p => p.ItemId).ToList();
            if (corrupt.Count > 0)
            {
                buffer.Remove(corrupt);
            }

            if (samples.Count == 0)
            {
                continue;
            }

            var batch = new DeviceTelemetryBatch(samples);
            var ack = await broker.TryUploadAsync(batch, ct) ?? await api.UploadDeviceSamplesAsync(batch, Guid.CreateVersion7(), ct);
            var settled = Settle(ack);
            LastSuccessfulUpload = DateTimeOffset.UtcNow;
            if (settled < samples.Count)
            {
                return;
            }
        }
    }

    /// <summary>Removes stored items and items the platform will never accept; returns how many are done.</summary>
    private int Settle(TelemetryAck ack)
    {
        buffer.Remove(ack.AcceptedIds);
        if (ack.RejectedIds is { Count: > 0 } rejected)
        {
            logger.LogWarning("Platform rejected {Count} invalid item(s); dropped", rejected.Count);
            buffer.Remove(rejected);
        }

        return ack.AcceptedIds.Count + (ack.RejectedIds?.Count ?? 0);
    }

    private async Task UploadProgressAsync(CancellationToken ct)
    {
        foreach (var item in buffer.Peek(BufferKind.Progress, 50))
        {
            var progress = TryDeserialize(item.Payload, AgentJsonContext.Default.DeploymentProgress);
            if (progress is not null)
            {
                await api.ReportProgressAsync(progress, ct);
            }

            buffer.Remove([item.ItemId]);
        }
    }

    private static T? TryDeserialize<T>(byte[] payload, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize(payload, typeInfo);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
