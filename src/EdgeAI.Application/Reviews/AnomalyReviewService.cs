using System.Text.Json;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Shared.Constants;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Reviews;

public sealed record AnomalyReviewDto(
    Guid Id, Guid DeviceId, string DeviceCode, string DeviceName, Guid ModelId, string ModelName, Guid ModelVersionId, string Version,
    DateTimeOffset WindowStart, DateTimeOffset WindowEnd, int InferenceCount, int AnomalyCount, double? MaxScore,
    ReviewStatus Status, string? Note, string? ReviewedByName, DateTimeOffset? ReviewedAt, DateTimeOffset CreatedAt);

public sealed record ReviewDecisionRequest(ReviewStatus Decision, string? Note);

public sealed record ReviewListQuery : PagingQuery
{
    public ReviewStatus? Status { get; init; }
    public Guid? DeviceId { get; init; }
    public Guid? ModelVersionId { get; init; }
}

/// <summary>How often people agreed with the model. Precision is null until something was judged.</summary>
public sealed record ReviewQualityDto(Guid ModelVersionId, string ModelName, string Version, int Open, int Confirmed, int FalseAlarms, double? Precision);

public sealed class ReviewDecisionRequestValidator : AbstractValidator<ReviewDecisionRequest>
{
    public ReviewDecisionRequestValidator()
    {
        RuleFor(x => x.Decision).IsInEnum().NotEqual(ReviewStatus.Open).WithMessage("Choose Confirmed or FalseAlarm.");
        RuleFor(x => x.Note).MaximumLength(1024);
    }
}

public interface IAnomalyReviewService
{
    /// <summary>Puts new windows with many anomalies on the list. Returns how many were added.</summary>
    Task<int> CollectAsync(CancellationToken ct);
    Task<PagedResult<AnomalyReviewDto>> ListAsync(ReviewListQuery query, CancellationToken ct);
    Task<AnomalyReviewDto> DecideAsync(Guid id, ReviewDecisionRequest request, CancellationToken ct);
    Task<IReadOnlyList<ReviewQualityDto>> QualityAsync(CancellationToken ct);
}

public sealed class AnomalyReviewService(IEdgeAiDbContext db, ISystemConfigReader config, ICurrentActor actor, IAuditWriter audit, TimeProvider clock) : IAnomalyReviewService
{
    /// <summary>Longer than the worker's interval, so a late run misses nothing; the unique key prevents doubles.</summary>
    private static readonly TimeSpan Lookback = TimeSpan.FromMinutes(15);

    public async Task<int> CollectAsync(CancellationToken ct)
    {
        if (!await config.GetBoolAsync(SystemConfigKeys.FeatureAnomalyReview, true, ct))
        {
            return 0;
        }

        var now = clock.GetUtcNow();
        var since = now - Lookback;
        var minimum = Math.Max(1, await config.GetIntAsync(SystemConfigKeys.ReviewMinAnomalies, 5, ct));
        var rate = (double)await config.GetDecimalAsync(SystemConfigKeys.ReviewMinAnomalyRate, 0.10m, ct);
        var pause = TimeSpan.FromMinutes(Math.Max(0, await config.GetIntAsync(SystemConfigKeys.ReviewPauseMinutes, 30, ct)));
        var candidates = await db.InferenceTelemetry.AsNoTracking()
            .Where(t => t.ReceivedAt >= since && t.AnomalyCount >= minimum && t.AnomalyCount >= rate * t.InferenceCount)
            .OrderBy(t => t.WindowStart)
            .Select(t => new { t.DeviceId, t.ModelVersionId, t.WindowStart, t.WindowEnd, t.InferenceCount, t.AnomalyCount, t.AnomalySamples }).ToListAsync(ct);
        if (candidates.Count == 0)
        {
            return 0;
        }

        var deviceIds = candidates.Select(c => c.DeviceId).Distinct().ToList();
        var latest = await db.AnomalyReviews.Where(r => deviceIds.Contains(r.DeviceId)).GroupBy(r => new { r.DeviceId, r.ModelVersionId }).Select(g => new { g.Key.DeviceId, g.Key.ModelVersionId, At = g.Max(r => r.WindowStart) })
            .ToDictionaryAsync(g => (g.DeviceId, g.ModelVersionId), g => g.At, ct);
        var added = 0;
        foreach (var c in candidates)
        {
            if (latest.TryGetValue((c.DeviceId, c.ModelVersionId), out var last) && c.WindowStart <= last + pause)
            {
                continue;
            }

            latest[(c.DeviceId, c.ModelVersionId)] = c.WindowStart;
            db.AnomalyReviews.Add(new AnomalyReview
            {
                DeviceId = c.DeviceId, ModelVersionId = c.ModelVersionId, WindowStart = c.WindowStart, WindowEnd = c.WindowEnd,
                InferenceCount = c.InferenceCount, AnomalyCount = c.AnomalyCount, MaxScore = MaxScore(c.AnomalySamples), CreatedAt = now,
            });
            added++;
        }

        await db.SaveChangesAsync(ct);
        return added;
    }

    public async Task<PagedResult<AnomalyReviewDto>> ListAsync(ReviewListQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var q = db.AnomalyReviews.AsNoTracking();
        if (query.Status is { } status) q = q.Where(r => r.Status == status);
        if (query.DeviceId is { } deviceId) q = q.Where(r => r.DeviceId == deviceId);
        if (query.ModelVersionId is { } versionId) q = q.Where(r => r.ModelVersionId == versionId);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var s = query.Search.Trim().ToUpperInvariant();
            q = q.Where(r => r.Device.DeviceCode.ToUpper().Contains(s) || r.Device.Name.ToUpper().Contains(s));
        }

        return await Project(q.OrderByDescending(r => r.WindowStart)).ToPagedResultAsync(query, ct);
    }

    public async Task<AnomalyReviewDto> DecideAsync(Guid id, ReviewDecisionRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var review = await db.AnomalyReviews.SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("AnomalyReview", id);
        var previous = review.Status;
        review.Status = request.Decision;
        review.Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        review.ReviewedBy = actor.RequiredUserId;
        review.ReviewedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("review.decide", "AnomalyReview", id, AuditOutcome.Success, new { review.DeviceId, From = previous, To = review.Status }), ct);
        return await Project(db.AnomalyReviews.AsNoTracking().Where(r => r.Id == id)).SingleAsync(ct);
    }

    public async Task<IReadOnlyList<ReviewQualityDto>> QualityAsync(CancellationToken ct)
    {
        var rows = await db.AnomalyReviews.AsNoTracking()
            .GroupBy(r => new { r.ModelVersionId, r.ModelVersion.Version, ModelName = r.ModelVersion.Model.Name })
            .Select(g => new { g.Key, Open = g.Count(r => r.Status == ReviewStatus.Open), Confirmed = g.Count(r => r.Status == ReviewStatus.Confirmed), False = g.Count(r => r.Status == ReviewStatus.FalseAlarm) })
            .ToListAsync(ct);
        return rows.OrderBy(r => r.Key.ModelName, StringComparer.Ordinal).ThenByDescending(r => r.Key.Version, StringComparer.Ordinal)
            .Select(r => new ReviewQualityDto(r.Key.ModelVersionId, r.Key.ModelName, r.Key.Version, r.Open, r.Confirmed, r.False,
                r.Confirmed + r.False == 0 ? null : Math.Round((double)r.Confirmed / (r.Confirmed + r.False), 3))).ToList();
    }

    private static double? MaxScore(string? samples)
    {
        if (samples is null)
        {
            return null;
        }

        var parsed = JsonSerializer.Deserialize<List<Shared.Agent.AnomalySample>>(samples, JsonDefaults.Options);
        return parsed is { Count: > 0 } ? parsed.Max(s => s.Score) : null;
    }

    private static IQueryable<AnomalyReviewDto> Project(IQueryable<AnomalyReview> q) => q.Select(r => new AnomalyReviewDto(
        r.Id, r.DeviceId, r.Device.DeviceCode, r.Device.Name, r.ModelVersion.ModelId, r.ModelVersion.Model.Name, r.ModelVersionId, r.ModelVersion.Version,
        r.WindowStart, r.WindowEnd, r.InferenceCount, r.AnomalyCount, r.MaxScore, r.Status, r.Note, r.ReviewedByUser == null ? null : r.ReviewedByUser.FullName, r.ReviewedAt, r.CreatedAt));
}
