using System.Text.Json;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Training;

/// <summary>Devices of one class that deliver the same readings: one shared model can serve them.</summary>
public static class SharedGroups
{
    public sealed record Member(Guid DatasetId, Guid DeviceId, string DeviceCode, long SampleCount, Guid? CategoryId);

    public sealed record Group(
        string Key,
        Guid DeviceClassId,
        string DeviceClassCode,
        string DeviceClassName,
        Guid? DeviceCategoryId,
        string? DeviceCategoryName,
        string SchemaKey,
        IReadOnlyList<string> Features,
        IReadOnlyList<Member> Datasets);

    public static string KeyOf(string classCode, string schemaKey) => $"{classCode}.{schemaKey}";

    /// <summary>Every class and feature set that at least two devices share, whatever their amount of data.</summary>
    public static async Task<List<Group>> LoadAsync(IEdgeAiDbContext db, long minSamples, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var rows = await db.TrainingDatasets.AsNoTracking()
            .Select(d => new
            {
                d.Id,
                d.DeviceId,
                d.Device.DeviceCode,
                d.SampleCount,
                d.SchemaKey,
                d.Features,
                ClassId = d.Device.DeviceClassId,
                CategoryId = d.Device.DeviceTypeId == null ? null : db.DeviceTypes.Where(t => t.Id == d.Device.DeviceTypeId).Select(t => (Guid?)t.CategoryId).FirstOrDefault(),
            })
            .ToListAsync(ct);
        var classes = await db.DeviceClasses.AsNoTracking().ToDictionaryAsync(c => c.Id, c => new { c.Code, c.Name }, ct);
        var categories = await db.DeviceCategories.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        return rows.GroupBy(r => (r.ClassId, r.SchemaKey))
            .Where(g => g.Select(r => r.DeviceId).Distinct().Count() >= 2 && classes.ContainsKey(g.Key.ClassId))
            .Select(g =>
            {
                var members = g.Select(r => new Member(r.Id, r.DeviceId, r.DeviceCode, r.SampleCount, r.CategoryId)).OrderBy(m => m.DeviceCode, StringComparer.Ordinal).ToList();
                var category = members.Select(m => m.CategoryId).Distinct().ToList() is [{ } only] ? only : (Guid?)null;
                var cls = classes[g.Key.ClassId];
                return new Group(KeyOf(cls.Code, g.Key.SchemaKey), g.Key.ClassId, cls.Code, cls.Name, category, category is { } c && categories.TryGetValue(c, out var n) ? n : null,
                    g.Key.SchemaKey, [.. g.First().Features], members);
            })
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToList();
    }
}

internal static class TrainingQueries
{
    public static async Task<TrainingRunDto> ToDtoAsync(IEdgeAiDbContext db, TrainingRun run, CancellationToken ct) =>
        (await ToDtosAsync(db, [run], ct))[0];

    public static async Task<List<TrainingRunDto>> ToDtosAsync(IEdgeAiDbContext db, IReadOnlyList<TrainingRun> runs, CancellationToken ct)
    {
        var deviceIds = runs.Where(r => r.DeviceId != null).Select(r => r.DeviceId!.Value).Distinct().ToList();
        var devices = await db.Devices.AsNoTracking().IgnoreQueryFilters().Where(d => deviceIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.DeviceCode, ct);
        var classes = await db.DeviceClasses.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var categories = await db.DeviceCategories.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var versionIds = runs.Where(r => r.ModelVersionId != null).Select(r => r.ModelVersionId!.Value).Distinct().ToList();
        var versions = (await db.ModelVersions.AsNoTracking().Where(v => versionIds.Contains(v.Id)).Select(v => new { v.Id, v.Version, v.Model.Name }).ToListAsync(ct))
            .ToDictionary(v => v.Id, v => new { v.Version, v.Name });
        return runs.Select(r =>
        {
            var version = r.ModelVersionId is { } vid && versions.TryGetValue(vid, out var v) ? v : null;
            return new TrainingRunDto(
                r.Id, r.Scope, r.TrainedOn, r.DeviceId, r.DeviceId is { } did && devices.TryGetValue(did, out var code) ? code : null,
                r.DeviceClassId is { } cid && classes.TryGetValue(cid, out var cls) ? cls : null,
                r.DeviceCategoryId is { } gid && categories.TryGetValue(gid, out var cat) ? cat : null,
                [.. r.DeviceCodes], r.SchemaKey, [.. r.Features], [.. r.LeftOut], r.Samples, r.TrainingSamples, r.HoldoutSamples, r.Components,
                r.ExplainedVariance, r.Threshold, r.FalseAlarmRate, r.CurrentFalseAlarmRate, r.CurrentModelVersion, r.Status, r.Reason,
                r.ModelId, version?.Name, r.ModelVersionId, version?.Version, r.CampaignId, DeviceResults(r.Metrics), r.StartedAt, r.FinishedAt);
        }).ToList();
    }

    /// <summary>Per-device results of a shared model, kept in the run's metrics.</summary>
    public static IReadOnlyList<SharedDeviceResultDto> DeviceResults(string? metrics)
    {
        if (string.IsNullOrWhiteSpace(metrics))
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(metrics);
            return document.RootElement.TryGetProperty("devices", out var devices) && devices.ValueKind == JsonValueKind.Array
                ? devices.Deserialize<List<SharedDeviceResultDto>>(JsonDefaults.Options) ?? []
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
