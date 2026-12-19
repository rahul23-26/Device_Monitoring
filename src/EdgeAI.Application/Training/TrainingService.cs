using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Application.Deployments;
using EdgeAI.Application.Devices;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Domain.Exceptions;
using EdgeAI.Shared.Constants;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Training;

/// <summary>What the console shows and does about automatic training.</summary>
public interface ITrainingService
{
    Task<TrainingOverviewDto> OverviewAsync(CancellationToken ct);
    Task<PagedResult<TrainingRunDto>> ListRunsAsync(TrainingRunListQuery query, CancellationToken ct);
    Task<TrainingRunDto> GetRunAsync(Guid id, CancellationToken ct);

    /// <summary>Trains the shared model of one group now, whatever the amount of new data.</summary>
    Task<SharedTrainingResultDto> TrainSharedNowAsync(string groupKey, CancellationToken ct);

    /// <summary>
    /// Prepares the rollout of a released model that waits for a person: to the devices it fits. The rollout is created by the
    /// signed-in user and follows the normal rules (approval by a second person when required, canary, automatic rollback).
    /// </summary>
    Task<CampaignDto> DistributeAsync(Guid runId, CancellationToken ct);
}

public sealed class TrainingService(
    IEdgeAiDbContext db,
    IAutomaticTrainingService automatic,
    IDeviceGroupService groups,
    ICampaignService campaigns,
    ISystemConfigReader config,
    ICurrentActor actor,
    IAuditWriter audit,
    TimeProvider clock) : ITrainingService
{
    public async Task<TrainingOverviewDto> OverviewAsync(CancellationToken ct)
    {
        var settings = await SettingsAsync(ct);
        var datasets = await db.TrainingDatasets.AsNoTracking()
            .OrderBy(d => d.Device.DeviceCode).ThenByDescending(d => d.LastReadingAt)
            .Select(d => new
            {
                d.Id,
                d.DeviceId,
                d.Device.DeviceCode,
                d.Device.Name,
                ClassName = db.DeviceClasses.Where(c => c.Id == d.Device.DeviceClassId).Select(c => c.Name).FirstOrDefault(),
                Category = d.Device.DeviceTypeId == null ? null : db.DeviceTypes.Where(t => t.Id == d.Device.DeviceTypeId).Select(t => t.Category.Name).FirstOrDefault(),
                d.SchemaKey,
                d.Features,
                d.SampleCount,
                d.DeviceSampleCount,
                d.FirstReadingAt,
                d.LastReadingAt,
                Current = db.ModelVersions.Where(v => v.Id == d.Device.CurrentModelVersionId).Select(v => new { v.Model.Name, v.Version }).FirstOrDefault(),
            })
            .ToListAsync(ct);
        var datasetDtos = datasets.Select(d => new TrainingDatasetDto(
            d.Id, d.DeviceId, d.DeviceCode, d.Name, d.ClassName ?? "?", d.Category, d.SchemaKey, [.. d.Features], d.SampleCount, d.DeviceSampleCount,
            d.FirstReadingAt, d.LastReadingAt, d.Current is null ? null : $"{d.Current.Name} {d.Current.Version}",
            d.Current is not null && d.Current.Name == AutomaticTrainingService.DeviceModelName(d.DeviceCode))).ToList();

        var shared = new List<SharedGroupDto>();
        if (actor.OrganisationId is null)
        {
            foreach (var group in await SharedGroups.LoadAsync(db, settings.MinSamples, ct))
            {
                var latest = await db.TrainingRuns.AsNoTracking().Where(r => r.Scope == TrainingScope.Shared && r.SchemaKey == group.SchemaKey && r.DeviceClassId == group.DeviceClassId)
                    .OrderByDescending(r => r.CreatedAt).FirstOrDefaultAsync(ct);
                var readyCodes = group.Datasets.Where(d => d.SampleCount >= settings.MinSamples).Select(d => d.DeviceCode).ToList();
                var ready = readyCodes.Count >= settings.SharedMinDevices;
                var state = latest is not null
                    ? latest.Status.ToString()
                    : ready ? "Due" : $"Collecting: {readyCodes.Count} of {settings.SharedMinDevices} devices have {settings.MinSamples:N0} readings";
                shared.Add(new SharedGroupDto(group.Key, group.DeviceClassId, group.DeviceClassName, group.DeviceCategoryName, group.SchemaKey, group.Features,
                    [.. group.Datasets.Select(d => d.DeviceCode)], readyCodes, group.Datasets.Sum(d => d.SampleCount), ready, state,
                    latest is null ? null : await TrainingQueries.ToDtoAsync(db, latest, ct)));
            }
        }

        var recent = await db.TrainingRuns.AsNoTracking().OrderByDescending(r => r.CreatedAt).Take(20).ToListAsync(ct);
        var since = clock.GetUtcNow().AddDays(-1);
        return new TrainingOverviewDto(
            settings,
            datasetDtos,
            shared,
            await TrainingQueries.ToDtosAsync(db, recent, ct),
            datasetDtos.Where(d => d.OwnModel).Select(d => d.DeviceId).Distinct().Count(),
            await db.TrainingRuns.CountAsync(r => r.CreatedAt >= since, ct),
            await db.TrainingRuns.CountAsync(r => r.Status == TrainingRunStatus.AwaitingApproval, ct));
    }

    public async Task<PagedResult<TrainingRunDto>> ListRunsAsync(TrainingRunListQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var runs = db.TrainingRuns.AsNoTracking().AsQueryable();
        if (query.DeviceId is { } deviceId)
        {
            var code = await db.Devices.Where(d => d.Id == deviceId).Select(d => d.DeviceCode).FirstOrDefaultAsync(ct);
            runs = runs.Where(r => r.DeviceId == deviceId || (code != null && r.DeviceCodes.Contains(code)));
        }

        if (query.Scope is { } scope)
        {
            runs = runs.Where(r => r.Scope == scope);
        }

        if (query.Status is { } status)
        {
            runs = runs.Where(r => r.Status == status);
        }

        var total = await runs.LongCountAsync(ct);
        var page = await runs.OrderByDescending(r => r.CreatedAt).Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(ct);
        return new PagedResult<TrainingRunDto>(await TrainingQueries.ToDtosAsync(db, page, ct), query.Page, query.PageSize, total);
    }

    public async Task<TrainingRunDto> GetRunAsync(Guid id, CancellationToken ct) =>
        await TrainingQueries.ToDtoAsync(db, await db.TrainingRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("TrainingRun", id), ct);

    public async Task<SharedTrainingResultDto> TrainSharedNowAsync(string groupKey, CancellationToken ct)
    {
        if (actor.OrganisationId is not null)
        {
            throw new ForbiddenException("Shared models are trained across organisations; only platform users can start one.");
        }

        await audit.WriteAsync(new AuditEntry("training.train_shared", "TrainingGroup", null, AuditOutcome.Success, new { Group = groupKey }), ct);
        return await automatic.TrainSharedAsync(groupKey, force: true, ct);
    }

    public async Task<CampaignDto> DistributeAsync(Guid runId, CancellationToken ct)
    {
        var run = await db.TrainingRuns.SingleOrDefaultAsync(r => r.Id == runId, ct) ?? throw new NotFoundException("TrainingRun", runId);
        if (run.Status != TrainingRunStatus.AwaitingApproval || run.ModelVersionId is null)
        {
            throw new BusinessRuleException("training_not_awaiting", $"Only a released model that waits for distribution can be distributed; this one is {run.Status}.");
        }

        var codes = run.Scope == TrainingScope.Shared
            ? TrainingQueries.DeviceResults(run.Metrics).Where(r => r.Fits).Select(r => r.DeviceCode).ToList()
            : [.. run.DeviceCodes];
        var devices = await db.Devices.Where(d => codes.Contains(d.DeviceCode)).Select(d => new { d.Id, d.DeviceCode, d.Name }).ToListAsync(ct);
        if (devices.Count == 0)
        {
            throw new BusinessRuleException("training_no_devices", "None of the devices the model fits is visible to you any more.");
        }

        var version = await db.ModelVersions.Where(v => v.Id == run.ModelVersionId).Select(v => new { v.Version, v.Model.Name }).SingleAsync(ct);
        var groupName = devices.Count == 1 ? $"Only {devices[0].DeviceCode}" : $"Automatic training {version.Name}"[..Math.Min(128, $"Automatic training {version.Name}".Length)];
        var group = (await groups.ListAsync(ct)).FirstOrDefault(g => g.Name == groupName)
                    ?? await groups.CreateAsync(new CreateDeviceGroupRequest(groupName, $"Devices the model {version.Name} was trained for"), ct);
        group = await groups.AddDevicesAsync(group.Id, new AddGroupDevicesRequest([.. devices.Select(d => d.Id)]), ct);
        var campaign = await campaigns.CreateAsync(new CreateCampaignRequest(
            $"{version.Name} {version.Version}"[..Math.Min(128, $"{version.Name} {version.Version}".Length)],
            $"Automatic training: distributed to {string.Join(", ", devices.Select(d => d.DeviceCode))}.",
            run.ModelVersionId.Value,
            [group.Id]), ct);
        run.CampaignId = campaign.Id;
        run.Status = TrainingRunStatus.Deploying;
        run.Reason = $"Distribution prepared by {actor.Name ?? "a user"}: start the rollout (after approval, when required).";
        run.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("training.distribute", "TrainingRun", run.Id, AuditOutcome.Success, new { Model = version.Name, version.Version, CampaignId = campaign.Id, Devices = devices.Select(d => d.DeviceCode) }), ct);
        return campaign;
    }

    private async Task<TrainingSettingsDto> SettingsAsync(CancellationToken ct) => new(
        await config.GetBoolAsync(SystemConfigKeys.TrainingEnabled, true, ct),
        await config.GetBoolAsync(SystemConfigKeys.TrainingAutoDeployDeviceModels, true, ct),
        await config.GetIntAsync(SystemConfigKeys.TrainingMinSamples, 1080, ct),
        Math.Max(2, await config.GetIntAsync(SystemConfigKeys.TrainingSharedMinDevices, 2, ct)),
        (double)await config.GetDecimalAsync(SystemConfigKeys.TrainingMaxFalseAlarmRate, 0.02m, ct),
        (double)await config.GetDecimalAsync(SystemConfigKeys.TrainingSharedRetrainGrowth, 0.25m, ct),
        await config.GetIntAsync(SystemConfigKeys.TrainingReadingsRetentionDays, 14, ct));
}
