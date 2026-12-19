using System.Globalization;
using System.Net;
using EdgeAI.EdgeAgent.Configuration;
using EdgeAI.EdgeAgent.Platform;
using EdgeAI.EdgeAgent.Simulation;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EdgeAI.EdgeAgent.Training;

/// <summary>
/// Sends the kept training readings to the platform, which keeps a dataset per device and feature set (for models shared by devices of
/// one kind). The time of the last reading sent is kept in data/training/upload.position, so a restart or a long time without a network
/// sends exactly what is missing; the platform also ignores readings it has already.
/// </summary>
public sealed class ReadingUploader(ReadingLog log, PlatformApiClient api, FaultInjection faults, IOptions<AgentOptions> options, ILogger<ReadingUploader> logger)
{
    public const int BatchSize = 500;
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan Unavailable = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan NotSupported = TimeSpan.FromMinutes(10);

    private bool _toldNotSupported;

    private string PositionFile => Path.Combine(log.Directory, "upload.position");

    public async Task RunAsync(CancellationToken ct)
    {
        if (!options.Value.TrainingUploadReadings)
        {
            logger.LogInformation("Training readings stay on this device (Agent:TrainingUploadReadings is false)");
            return;
        }

        var wait = TimeSpan.FromSeconds(30);
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(wait, ct);
            wait = await SendAsync(ct);
        }
    }

    /// <summary>The time of the last reading the platform has; readings up to it are not sent again.</summary>
    public DateTimeOffset Position
    {
        get
        {
            try
            {
                return File.Exists(PositionFile) && DateTimeOffset.TryParse(File.ReadAllText(PositionFile).Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var ts)
                    ? ts
                    : DateTimeOffset.MinValue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return DateTimeOffset.MinValue;
            }
        }

        private set
        {
            Directory.CreateDirectory(log.Directory);
            var temp = PositionFile + ".tmp";
            File.WriteAllText(temp, value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            File.Move(temp, PositionFile, overwrite: true);
        }
    }

    /// <summary>One attempt; returns how long to wait before the next.</summary>
    public async Task<TimeSpan> SendAsync(CancellationToken ct)
    {
        if (faults.Disconnected)
        {
            return Interval;
        }

        var batch = log.ReadAfter(Position, BatchSize);
        if (batch.Count == 0)
        {
            return Interval;
        }

        var readings = batch.Times.Select((t, i) => new AgentReading(t, batch.Rows[i])).ToList();
        try
        {
            var added = await api.SendTrainingReadingsAsync(new AgentReadingBatch(batch.Features, readings, log.CountAll()), ct);
            Position = batch.Times[^1];
            logger.LogDebug("Sent {Count} training reading(s) to the platform ({Added} new there)", batch.Count, added);
            return batch.Count == BatchSize ? TimeSpan.FromSeconds(1) : Interval;
        }
        catch (PlatformApiException ex) when (ex.Status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            if (!_toldNotSupported)
            {
                _toldNotSupported = true;
                logger.LogWarning("The platform does not take training readings yet (older version); they are kept on the device and offered again every {Minutes} minutes", NotSupported.TotalMinutes);
            }

            return NotSupported;
        }
        catch (PlatformApiException ex) when (ex.Status is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity)
        {
            // The platform refuses these readings as they are: sending them again cannot help, the next ones may be accepted.
            Position = batch.Times[^1];
            logger.LogWarning("The platform refused {Count} training reading(s): {Error}", batch.Count, ex.Message);
            return Interval;
        }
        catch (Exception ex) when (ex is PlatformApiException or HttpRequestException or IOException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogDebug("Training readings not sent ({Error}); trying again later", ex.Message);
            return Unavailable;
        }
    }
}
