using System.Net;
using EdgeAI.EdgeAgent.Platform;
using EdgeAI.EdgeAgent.Simulation;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Logging;

namespace EdgeAI.EdgeAgent.Problems;

/// <summary>
/// Sends the journal to the platform. What cannot be sent stays in the journal for the next attempt; a platform that does not know
/// the endpoint yet (older version) is asked again every ten minutes.
/// </summary>
public sealed class ProblemUploader(ProblemJournal journal, PlatformApiClient api, FaultInjection faults, ILogger<ProblemUploader> logger)
{
    public const int BatchSize = 100;
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan Unavailable = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan NotSupported = TimeSpan.FromMinutes(10);

    private bool _toldNotSupported;

    public async Task RunAsync(CancellationToken ct)
    {
        var wait = TimeSpan.FromSeconds(5);
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(wait, ct);
            wait = await SendAsync(ct);
        }
    }

    /// <summary>One attempt; returns how long to wait before the next.</summary>
    public async Task<TimeSpan> SendAsync(CancellationToken ct)
    {
        if (journal.Count == 0 || faults.Disconnected)
        {
            return Interval;
        }

        var batch = journal.Take(BatchSize);
        try
        {
            await api.ReportErrorsAsync(new AgentErrorBatch(batch), ct);
            logger.LogInformation("Reported {Count} problem(s) to the platform", batch.Count);
            return journal.Count > 0 ? TimeSpan.FromSeconds(1) : Interval;
        }
        catch (PlatformApiException ex) when (ex.Status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            journal.PutBack(batch);
            if (!_toldNotSupported)
            {
                _toldNotSupported = true;
                logger.LogWarning("The platform does not take problem reports yet (older version); {Count} kept on the device and offered again every {Minutes} minutes", journal.Count, NotSupported.TotalMinutes);
            }

            return NotSupported;
        }
        catch (PlatformApiException ex) when (ex.Status is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity)
        {
            // The platform refuses these reports as they are: sending them again cannot help.
            logger.LogWarning("The platform refused {Count} problem report(s): {Error}", batch.Count, ex.Message);
            return Interval;
        }
        catch (Exception ex) when (ex is PlatformApiException or HttpRequestException or IOException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            journal.PutBack(batch);
            logger.LogDebug("Problem reports not sent ({Error}); trying again later", ex.Message);
            return Unavailable;
        }
    }
}
