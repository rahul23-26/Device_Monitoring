using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Application.Deployments;
using EdgeAI.Application.Devices;
using EdgeAI.Application.Evaluations;
using EdgeAI.Application.Models;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Shared.Constants;
using EdgeAI.Shared.Training;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace EdgeAI.Application.Training;

/// <summary>
/// The platform side of automatic training, run by the training worker as the <see cref="TrainingAccount"/>:
/// a model a device trained on its own readings is registered, packaged, signed, verified, tested and released like any upload, then
/// rolled out to that device alone (health checks and automatic rollback included); devices of one class with the same readings get a
/// shared model trained here, which waits for a person to approve its distribution.
/// </summary>
public interface IAutomaticTrainingService
{
    /// <summary>Registers the models devices sent and starts their rollouts. Returns how many runs were handled.</summary>
    Task<int> RegisterReceivedAsync(CancellationToken ct);

    /// <summary>Marks runs whose rollout ended as deployed or rolled back.</summary>
    Task<int> TrackRolloutsAsync(CancellationToken ct);

    /// <summary>Trains shared models for groups whose data grew or changed (all of them, or one group, when forced).</summary>
    Task<SharedTrainingResultDto> TrainSharedAsync(string? groupKey, bool force, CancellationToken ct);

    /// <summary>Deletes training readings past the retention period.</summary>
    Task<int> PruneAsync(CancellationToken ct);
}

public sealed partial class AutomaticTrainingService(
    IEdgeAiDbContext db,
    ActorOverride actorOverride,
    IPasswordHasher hasher,
    IModelService models,
    IPackagingService packaging,
    ISigningService signing,
    IVerificationService verification,
    IEvaluationService evaluation,
    IDeviceGroupService groups,
    ICampaignService campaigns,
    IObjectStorage storage,
    ISystemConfigReader config,
    IAuditWriter audit,
    TimeProvider clock,
    ILogger<AutomaticTrainingService> logger) : IAutomaticTrainingService
{
    public const string TaskType = "anomaly-detection";
    /// <summary>Readings of one device a shared model is trained on at most (2 days and 8 hours at one every 10 seconds).</summary>
    public const int SharedSamplesPerDevice = 20_160;
    /// <summary>Newest readings of a device the platform tests its model on.</summary>
    public const int EvaluationReadings = 2000;
    private static readonly TimeSpan FailedRetryAfter = TimeSpan.FromHours(1);

    public async Task<int> RegisterReceivedAsync(CancellationToken ct)
    {
        if (!await config.GetBoolAsync(SystemConfigKeys.TrainingEnabled, true, ct))
        {
            return 0;
        }

        var ids = await db.TrainingRuns.Where(r => r.Status == TrainingRunStatus.Received).OrderBy(r => r.CreatedAt).Select(r => r.Id).Take(10).ToListAsync(ct);
        if (ids.Count == 0)
        {
            return 0;
        }

        using var _ = await ActAsTrainingAsync(ct);
        foreach (var id in ids)
        {
            var run = await db.TrainingRuns.SingleAsync(r => r.Id == id, ct);
            try
            {
                await RegisterDeviceModelAsync(run, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Automatic training run {Run}: the model could not be registered or rolled out", run.Id);
                // The services save as they go; whatever they left half-done is dropped, the run itself records the failure.
                db.ClearTracking();
                run = await db.TrainingRuns.SingleAsync(r => r.Id == id, ct);
                End(run, TrainingRunStatus.Failed, $"The platform could not finish it: {ex.Message}");
                await db.SaveChangesAsync(ct);
            }
        }

        return ids.Count;
    }

    public async Task<int> TrackRolloutsAsync(CancellationToken ct)
    {
        var runs = await db.TrainingRuns.Where(r => r.Status == TrainingRunStatus.Deploying && r.CampaignId != null).ToListAsync(ct);
        var changed = 0;
        foreach (var run in runs)
        {
            var status = await db.DeploymentCampaigns.IgnoreQueryFilters().Where(c => c.Id == run.CampaignId).Select(c => (CampaignStatus?)c.Status).FirstOrDefaultAsync(ct);
            switch (status)
            {
                case CampaignStatus.Successful:
                    End(run, TrainingRunStatus.Deployed, run.Scope == TrainingScope.Device
                        ? "The rollout finished: the device runs the model trained on its own readings."
                        : "The rollout finished: the devices run the shared model.");
                    changed++;
                    break;
                case CampaignStatus.Failed or CampaignStatus.RolledBack or CampaignStatus.Cancelled or null:
                    End(run, TrainingRunStatus.RolledBack, $"The rollout ended {(status is null ? "without a record" : status.ToString()!.ToLowerInvariant())}: the devices run their previous model. See the deployment for the reason.");
                    changed++;
                    break;
            }
        }

        if (changed > 0)
        {
            await db.SaveChangesAsync(ct);
        }

        return changed;
    }

    public async Task<SharedTrainingResultDto> TrainSharedAsync(string? groupKey, bool force, CancellationToken ct)
    {
        if (!force && !await config.GetBoolAsync(SystemConfigKeys.TrainingEnabled, true, ct))
        {
            return new SharedTrainingResultDto(0, 0, []);
        }

        var minSamples = await config.GetIntAsync(SystemConfigKeys.TrainingMinSamples, 1080, ct);
        var minDevices = Math.Max(2, await config.GetIntAsync(SystemConfigKeys.TrainingSharedMinDevices, 2, ct));
        var maxFalseAlarms = (double)await config.GetDecimalAsync(SystemConfigKeys.TrainingMaxFalseAlarmRate, 0.02m, ct);
        var growth = (double)await config.GetDecimalAsync(SystemConfigKeys.TrainingSharedRetrainGrowth, 0.25m, ct);
        var candidates = await SharedGroups.LoadAsync(db, minSamples, ct);
        if (groupKey is not null)
        {
            candidates = candidates.Where(g => g.Key == groupKey).ToList();
            if (candidates.Count == 0)
            {
                throw new NotFoundException("Training group", groupKey);
            }
        }

        var runs = new List<TrainingRunDto>();
        using var _ = await ActAsTrainingAsync(ct);
        foreach (var group in candidates)
        {
            var ready = group.Datasets.Where(d => d.SampleCount >= minSamples).ToList();
            if (ready.Count < minDevices)
            {
                continue;
            }

            var total = ready.Sum(d => Math.Min(d.SampleCount, SharedSamplesPerDevice));
            var last = await db.TrainingRuns.Where(r => r.Scope == TrainingScope.Shared && r.SchemaKey == group.SchemaKey && r.DeviceClassId == group.DeviceClassId)
                .OrderByDescending(r => r.CreatedAt).FirstOrDefaultAsync(ct);
            if (!force && last is not null && !Due(last, ready.Select(d => d.DeviceCode), total, growth))
            {
                continue;
            }

            var run = await TrainSharedGroupAsync(group, ready, maxFalseAlarms, minDevices, ct);
            runs.Add(await TrainingQueries.ToDtoAsync(db, run, ct));
        }

        return new SharedTrainingResultDto(candidates.Count, runs.Count, runs);

        bool Due(TrainingRun last, IEnumerable<string> devices, long samples, double grow) =>
            (last.Status == TrainingRunStatus.Failed && clock.GetUtcNow() - last.CreatedAt >= FailedRetryAfter)
            || devices.Except(last.DeviceCodes, StringComparer.Ordinal).Any()
            || samples >= last.Samples * (1 + grow);
    }

    public async Task<int> PruneAsync(CancellationToken ct)
    {
        var days = Math.Max(1, await config.GetIntAsync(SystemConfigKeys.TrainingReadingsRetentionDays, 14, ct));
        var cutoff = clock.GetUtcNow().AddDays(-days);
        var removed = await db.TrainingReadings.Where(r => r.Ts < cutoff).ExecuteDeleteAsync(ct);
        if (removed > 0)
        {
            var datasets = await db.TrainingDatasets.Where(d => d.FirstReadingAt < cutoff).ToListAsync(ct);
            foreach (var dataset in datasets)
            {
                var stats = await db.TrainingReadings.Where(r => r.DatasetId == dataset.Id).GroupBy(_ => 1)
                    .Select(g => new { Count = g.LongCount(), First = g.Min(r => r.Ts), Last = g.Max(r => r.Ts) }).FirstOrDefaultAsync(ct);
                dataset.SampleCount = stats?.Count ?? 0;
                dataset.FirstReadingAt = stats?.First;
                dataset.LastReadingAt = stats?.Last;
                dataset.UpdatedAt = clock.GetUtcNow();
            }

            await db.SaveChangesAsync(ct);
        }

        return removed;
    }

    // ------------------------------------------------------------------ device models

    private async Task RegisterDeviceModelAsync(TrainingRun run, CancellationToken ct)
    {
        var device = await db.Devices.IgnoreQueryFilters().SingleOrDefaultAsync(d => d.Id == run.DeviceId, ct)
            ?? throw new InvalidOperationException("the device no longer exists");
        if (run.ModelObjectKey is null || !await storage.ExistsAsync(run.ModelObjectKey, ct))
        {
            throw new InvalidOperationException("the model file the device sent is missing");
        }

        byte[] onnx;
        await using (var stored = (await storage.GetAsync(run.ModelObjectKey, ct)).Content)
        using (var buffer = new MemoryStream())
        {
            await stored.CopyToAsync(buffer, ct);
            onnx = buffer.ToArray();
        }

        var name = DeviceModelName(device.DeviceCode);
        var notes = string.Create(CultureInfo.InvariantCulture,
            $"Trained automatically on {device.DeviceCode} with {run.TrainingSamples:N0} of its own readings ({string.Join(", ", run.Features)}). Tested on its {run.HoldoutSamples:N0} newest readings: {run.FalseAlarmRate:P1} flagged at threshold {run.Threshold:0.###}") +
            (run.CurrentFalseAlarmRate is { } current ? string.Create(CultureInfo.InvariantCulture, $" (the model in use, {run.CurrentModelVersion}: {current:P1})") : string.Empty) +
            (run.Components is { } k && run.ExplainedVariance is { } ev ? string.Create(CultureInfo.InvariantCulture, $". {k} components explain {ev:P0} of the variance.") : ".");
        var description = $"Trained automatically on the readings of {device.DeviceCode} ({device.Name}); runs on that device only.";
        // Tested on the device's newest readings on the platform, when it sends them (the device tested it on the same ones).
        var readings = await db.TrainingReadings.Where(r => r.Dataset.DeviceId == device.Id && r.Dataset.SchemaKey == run.SchemaKey)
            .OrderByDescending(r => r.Ts).Take(EvaluationReadings).Select(r => r.Values).ToListAsync(ct);
        var version = await RegisterAsync(run, name, description, onnx, [device.DeviceClassId], notes, readings, ct);
        // The registry keeps its own copy; the file as the device sent it is not needed any more.
        await storage.DeleteAsync(run.ModelObjectKey, ct);
        run.ModelObjectKey = null;
        if (version is null)
        {
            await db.SaveChangesAsync(ct);
            return;
        }

        if (!await config.GetBoolAsync(SystemConfigKeys.TrainingAutoDeployDeviceModels, true, ct))
        {
            End(run, TrainingRunStatus.AwaitingApproval, "Released. Automatic rollout is switched off (training.auto_deploy_device_models): distribute it on the Training page.", finished: false);
            await db.SaveChangesAsync(ct);
            return;
        }

        var group = await DeviceAloneGroupAsync(device, ct);
        var campaign = await campaigns.CreateAsync(new CreateCampaignRequest(
            $"{name} {version} to {device.DeviceCode}"[..Math.Min(128, $"{name} {version} to {device.DeviceCode}".Length)],
            "Automatic training: the model the device trained on its own readings, after it passed its tests on the device and on the platform.",
            run.ModelVersionId!.Value,
            [group],
            CanaryPercent: 100,
            AutoRollback: true), ct);
        run.CampaignId = campaign.Id;
        End(run, TrainingRunStatus.Deploying, "Passed its tests on the device and on the platform; released and rolling out to the device.", finished: false);
        await db.SaveChangesAsync(ct);
        await campaigns.StartAsync(campaign.Id, ct);
        await audit.WriteAsync(new AuditEntry("training.deploy", "TrainingRun", run.Id, AuditOutcome.Success, new { Device = device.DeviceCode, Model = name, Version = version, CampaignId = campaign.Id }), ct);
    }

    /// <summary>The group "Only &lt;code&gt;" the console uses to send a model to one device, created when missing.</summary>
    private async Task<Guid> DeviceAloneGroupAsync(Device device, CancellationToken ct)
    {
        foreach (var name in new[] { $"Only {device.DeviceCode}", $"Automatic training {device.DeviceCode}" })
        {
            var group = (await groups.ListAsync(ct)).FirstOrDefault(g => g.Name == name)
                        ?? await groups.CreateAsync(new CreateDeviceGroupRequest(name, $"Rollouts to {device.Name} alone"), ct);
            var entity = await db.DeviceGroups.IgnoreQueryFilters().SingleAsync(g => g.Id == group.Id, ct);
            if (entity.OrganisationId is null && device.OrganisationId is not null && group.DeviceCount == 0)
            {
                // The device's organisation sees the rollout: the group and the campaign follow the device.
                entity.OrganisationId = device.OrganisationId;
                await db.SaveChangesAsync(ct);
            }

            group = await groups.AddDevicesAsync(group.Id, new AddGroupDevicesRequest([device.Id]), ct);
            if (group.DeviceCount == 1)
            {
                return group.Id;
            }
        }

        throw new InvalidOperationException($"the groups for rollouts to {device.DeviceCode} alone contain other devices");
    }

    // ------------------------------------------------------------------ shared models

    private async Task<TrainingRun> TrainSharedGroupAsync(SharedGroups.Group group, IReadOnlyList<SharedGroups.Member> ready, double maxFalseAlarms, int minDevices, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var run = new TrainingRun
        {
            Scope = TrainingScope.Shared,
            TrainedOn = TrainingLocation.Platform,
            DeviceClassId = group.DeviceClassId,
            DeviceCategoryId = group.DeviceCategoryId,
            DeviceCodes = [.. ready.Select(d => d.DeviceCode).Order(StringComparer.Ordinal)],
            SchemaKey = group.SchemaKey,
            Features = [.. group.Features],
            Status = TrainingRunStatus.Failed,
            Reason = "started",
            StartedAt = now,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.TrainingRuns.Add(run);
        try
        {
            var devices = new List<DeviceReadings>();
            foreach (var member in ready)
            {
                var rows = await db.TrainingReadings.Where(r => r.DatasetId == member.DatasetId).OrderByDescending(r => r.Ts).Take(SharedSamplesPerDevice)
                    .Select(r => r.Values).ToListAsync(ct);
                rows.Reverse();
                devices.Add(new DeviceReadings(member.DeviceCode, group.Features, rows));
            }

            var choice = ModelTraining.ChooseSharedFeatures(devices);
            run.LeftOut = [.. choice.MachineSpecific];
            run.Features = [.. choice.Kept];
            run.Samples = devices.Sum(d => d.Rows.Count);
            if (choice.Kept.Count < 2)
            {
                End(run, TrainingRunStatus.Rejected, $"The devices differ in almost every reading ({string.Join(", ", choice.MachineSpecific)}): each keeps its own model.");
                await db.SaveChangesAsync(ct);
                return run;
            }

            var settings = TrainingSettings.Default with { MaxFalseAlarmRate = maxFalseAlarms };
            var train = new List<double[]>();
            var holdouts = new List<(string Device, List<double[]> Rows)>();
            foreach (var device in devices)
            {
                var rows = ModelTraining.Project(device.Features, device.Rows, choice.Kept);
                var holdout = Math.Clamp((int)(rows.Count * settings.HoldoutFraction), 10, rows.Count / 2);
                train.AddRange(rows.Take(rows.Count - holdout));
                holdouts.Add((device.DeviceCode, rows.Skip(rows.Count - holdout).ToList()));
            }

            var (weights, report) = await Task.Run(() => AutoencoderTrainer.Train(train, choice.Kept.Count), ct);
            var threshold = report.SuggestedThreshold;
            var results = holdouts.Select(h =>
            {
                var result = ModelTraining.Evaluate(row => ModelTraining.Score(weights, row), h.Rows, threshold);
                return new SharedDeviceResultDto(h.Device, result.Samples, result.FalseAlarmRate, ModelTraining.Passes(result, settings));
            }).ToList();
            var pooled = ModelTraining.Evaluate(row => ModelTraining.Score(weights, row), holdouts.SelectMany(h => h.Rows).ToList(), threshold);
            run.TrainingSamples = train.Count;
            run.HoldoutSamples = pooled.Samples;
            run.Components = report.Components;
            run.ExplainedVariance = report.ExplainedVariance;
            run.Threshold = threshold;
            run.FalseAlarmRate = pooled.FalseAlarmRate;
            run.Metrics = JsonSerializer.Serialize(new { report, devices = results }, JsonDefaults.Options);
            var fits = results.Where(r => r.Fits).Select(r => r.DeviceCode).ToList();
            if (fits.Count < minDevices)
            {
                End(run, TrainingRunStatus.Rejected, string.Create(CultureInfo.InvariantCulture,
                    $"The shared model fits {fits.Count} of {results.Count} devices (at most {maxFalseAlarms:P1} false alarms on each one's newest readings); at least {minDevices} are needed."));
                await db.SaveChangesAsync(ct);
                return run;
            }

            var onnx = new OnnxModelBuilder { Weights = weights, ProducerName = "edgeai-platform-training" }.Build();
            run.BaselineStats = JsonSerializer.Serialize(SensorBaseline.FromSamples(choice.Kept, train), JsonDefaults.Options);
            var name = SharedModelName(group.DeviceClassCode, group.SchemaKey);
            var notes = string.Create(CultureInfo.InvariantCulture,
                $"Shared model of {group.DeviceClassName} devices with the same readings, trained on the platform with {train.Count:N0} readings of {string.Join(", ", run.DeviceCodes)}. Inputs: {string.Join(", ", choice.Kept)}")
                + (choice.MachineSpecific.Count > 0 ? $"; left out as machine-specific: {string.Join(", ", choice.MachineSpecific)}" : string.Empty)
                + string.Create(CultureInfo.InvariantCulture, $". Fits {fits.Count} of {results.Count} devices at threshold {threshold:0.###}.");
            var version = await RegisterAsync(run, name, $"Shared by {group.DeviceClassName} devices that deliver {string.Join(", ", choice.Kept)}; trained automatically on the platform.", onnx, [group.DeviceClassId], notes,
                holdouts.Where(h => fits.Contains(h.Device)).SelectMany(h => h.Rows).ToList(), ct);
            if (version is not null)
            {
                End(run, TrainingRunStatus.AwaitingApproval, string.Create(CultureInfo.InvariantCulture,
                    $"Passed its tests and is released. It fits {string.Join(", ", fits)}; it reaches them once a person distributes it (and the rollout is approved)."), finished: false);
            }

            await db.SaveChangesAsync(ct);
            return run;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Shared training of group {Group} failed", group.Key);
            db.ClearTracking();
            var failed = await db.TrainingRuns.SingleOrDefaultAsync(r => r.Id == run.Id, ct);
            if (failed is null)
            {
                failed = run;
                db.TrainingRuns.Add(failed);
            }

            End(failed, TrainingRunStatus.Failed, $"The shared training failed: {ex.Message}");
            await db.SaveChangesAsync(ct);
            return failed;
        }
    }

    // ------------------------------------------------------------------ common

    /// <summary>
    /// Uploads, packages, signs, verifies, tests and releases the model as the next version. Returns the version, or null when the
    /// platform's test failed (the run is then rejected and the version stays unreleased).
    /// </summary>
    private async Task<string?> RegisterAsync(TrainingRun run, string name, string description, byte[] onnx, IReadOnlyList<Guid> classes, string notes, IReadOnlyList<double[]> readings, CancellationToken ct)
    {
        var modelId = await db.Models.Where(m => m.Name == name).Select(m => (Guid?)m.Id).FirstOrDefaultAsync(ct)
                      ?? (await models.CreateAsync(new CreateModelRequest(name, description, TaskType), ct)).Id;
        var existing = await db.ModelVersions.Where(v => v.ModelId == modelId).Select(v => v.Version).ToListAsync(ct);
        var next = existing.Select(v => VersionPattern().Match(v)).Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).DefaultIfEmpty(0).Max() + 1;
        var version = string.Create(CultureInfo.InvariantCulture, $"1.0.{next}");
        var input = JsonSerializer.Serialize(new[] { new { name = "input", dtype = "float32", shape = new[] { -1, run.Features.Count } } }, JsonDefaults.Options);
        var output = JsonSerializer.Serialize(new[] { new { name = "reconstruction_error", dtype = "float32", shape = new[] { -1, 1 } } }, JsonDefaults.Options);
        ModelVersionDto uploaded;
        try
        {
            uploaded = await models.UploadVersionAsync(modelId, new CreateModelVersionRequest(version, ModelFormat.Onnx, input, output, classes, run.BaselineStats, notes[..Math.Min(notes.Length, 2048)]),
            new UploadedFile($"{name}-{version}.onnx", onnx.LongLength, () => new MemoryStream(onnx, writable: false)), ct);
        }
        catch (ConflictException ex)
        {
            // The same training data gives the same model: there is nothing new to test or roll out.
            End(run, TrainingRunStatus.Rejected, "Nothing new: " + ex.Message);
            await db.SaveChangesAsync(ct);
            return null;
        }

        run.ModelId = modelId;
        run.ModelVersionId = uploaded.Id;
        var entity = await db.ModelVersions.SingleAsync(v => v.Id == uploaded.Id, ct);
        entity.AnomalyThreshold = run.Threshold;
        await db.SaveChangesAsync(ct);

        await packaging.PackageAsync(modelId, uploaded.Id, ct);
        await signing.SignAsync(modelId, uploaded.Id, ct);
        var verified = await verification.VerifyAsync(modelId, uploaded.Id, ct);
        if (!verified.IsValid)
        {
            End(run, TrainingRunStatus.Rejected, "The signature check of the new package failed: " + string.Join("; ", verified.Checks.Where(c => !c.Passed).Select(c => c.Detail)));
            await db.SaveChangesAsync(ct);
            return null;
        }

        var test = await evaluation.RunAsync(modelId, uploaded.Id, ct, run.Threshold, readings.Count == 0 ? null : [.. readings.Select(r => Array.ConvertAll(r, v => (float)v))]);
        if (!test.Passed)
        {
            End(run, TrainingRunStatus.Rejected, "The platform's test failed: " + string.Join("; ", test.Checks.Where(c => !c.Passed).Select(c => $"{c.Name} {c.Measured} (limit {c.Limit})")));
            await db.SaveChangesAsync(ct);
            return null;
        }

        await models.ReleaseAsync(modelId, uploaded.Id, ct);
        return version;
    }

    private void End(TrainingRun run, TrainingRunStatus status, string reason, bool finished = true)
    {
        var now = clock.GetUtcNow();
        run.Status = status;
        run.Reason = reason.Length > 1024 ? reason[..1024] : reason;
        run.UpdatedAt = now;
        if (finished)
        {
            run.FinishedAt ??= now;
        }
    }

    private async Task<IDisposable> ActAsTrainingAsync(CancellationToken ct)
    {
        var userId = await TrainingAccount.EnsureAsync(db, hasher, clock, ct);
        return actorOverride.Use(new TrainingActor(userId));
    }

    public static string DeviceModelName(string deviceCode) => Truncate("auto-" + Slug(deviceCode));

    public static string SharedModelName(string classCode, string schemaKey) => Truncate($"shared-{Slug(classCode)}-{schemaKey}");

    private static string Slug(string text) => NotSlug().Replace(text.ToLowerInvariant(), "-").Trim('-');

    private static string Truncate(string name) => name.Length <= 120 ? name : name[..120].TrimEnd('-');

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotSlug();

    [GeneratedRegex(@"^1\.0\.(\d+)$")]
    private static partial Regex VersionPattern();
}
