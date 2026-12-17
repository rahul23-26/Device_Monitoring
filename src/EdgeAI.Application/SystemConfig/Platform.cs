using System.Collections.Concurrent;
using System.Diagnostics;
using EdgeAI.Application.Abstractions;
using EdgeAI.Shared.Constants;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.SystemConfig;

/// <summary>Feature flags for the signed-in user's console: key without the "feature." prefix -> on or off.</summary>
public interface IFeatureService
{
    Task<IReadOnlyDictionary<string, bool>> ListAsync(CancellationToken ct);
}

public sealed class FeatureService(IEdgeAiDbContext db) : IFeatureService
{
    public async Task<IReadOnlyDictionary<string, bool>> ListAsync(CancellationToken ct)
    {
        var flags = await db.SystemConfigurations.AsNoTracking()
            .Where(c => c.Key.StartsWith(SystemConfigKeys.FeaturePrefix) || c.Key == SystemConfigKeys.ApprovalDeploymentsRequired)
            .Select(c => new { c.Key, c.Value }).ToListAsync(ct);
        return flags.ToDictionary(
            f => f.Key == SystemConfigKeys.ApprovalDeploymentsRequired ? "approval" : f.Key[SystemConfigKeys.FeaturePrefix.Length..],
            f => bool.TryParse(f.Value, out var on) && on,
            StringComparer.Ordinal);
    }
}

public sealed record JobStatusDto(string Name, string Description, int IntervalSeconds, DateTimeOffset? LastRunAt, double? LastDurationMs, long Runs, long Failures, string? LastError, DateTimeOffset? LastFailureAt, string? LastResult);

/// <summary>Records what the background jobs of this process did. In memory: a restart starts the counters again.</summary>
public sealed class JobMonitor(TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, JobStatusDto> _jobs = new(StringComparer.Ordinal);

    public IReadOnlyList<JobStatusDto> List() => [.. _jobs.Values.OrderBy(j => j.Name, StringComparer.Ordinal)];

    public void Register(string name, string description, TimeSpan interval) =>
        _jobs.AddOrUpdate(name, _ => new JobStatusDto(name, description, (int)interval.TotalSeconds, null, null, 0, 0, null, null, null), (_, j) => j with { IntervalSeconds = (int)interval.TotalSeconds });

    /// <summary>Runs a registered job and records the outcome; a failure is recorded and thrown on.</summary>
    public async Task RunAsync(string name, Func<Task<string?>> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        var started = clock.GetUtcNow();
        var watch = Stopwatch.StartNew();
        try
        {
            var result = await work();
            _jobs[name] = _jobs[name] with { LastRunAt = started, LastDurationMs = Math.Round(watch.Elapsed.TotalMilliseconds, 1), Runs = _jobs[name].Runs + 1, LastResult = result };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The type only: messages can contain connection details. The full error is in the log.
            _jobs[name] = _jobs[name] with { LastRunAt = started, LastDurationMs = Math.Round(watch.Elapsed.TotalMilliseconds, 1), Runs = _jobs[name].Runs + 1, Failures = _jobs[name].Failures + 1, LastError = ex.GetType().Name, LastFailureAt = started };
            throw;
        }
    }
}
