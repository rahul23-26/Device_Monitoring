using System.Net;
using System.Net.Http.Json;
using EdgeAI.Application.Common;
using EdgeAI.Application.Deployments;
using EdgeAI.Application.Training;
using EdgeAI.Domain.Enums;
using EdgeAI.Infrastructure.Messaging;
using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Constants;
using EdgeAI.Shared.Manifest;
using EdgeAI.Shared.Training;
using EdgeAI.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace EdgeAI.API.Tests;

/// <summary>
/// Automatic training end to end: devices send their readings, a device's own model is registered, signed, tested and rolled out to it
/// without approval (and rolled back when it fails there), and a shared model for devices of one kind waits for a person to distribute it.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class TrainingApiTests(TestDatabase db) : IDisposable
{
    private readonly ApiFactory _factory = new(db);

    public void Dispose() => _factory.Dispose();

    /// <summary>Feature names unique to this run, so its shared group holds only its own devices.</summary>
    private static string[] FeaturesOf(string tag) => [.. new[] { "cpu_pct", "disk_used_pct", "mem_used_pct", "net_rx_kbps", "net_tx_kbps", $"t{tag}_load" }.Order(StringComparer.Ordinal)];

    /// <summary>A quiet PC; <paramref name="disk"/> differs between machines. Values in the ordinal order of <see cref="FeaturesOf"/>.</summary>
    private static List<double[]> Normal(int count, int seed, double disk)
    {
        var rnd = new Random(seed);
        var rows = new List<double[]>();
        for (var i = 0; i < count; i++)
        {
            var load = 12 + (6 * Math.Sin(i / 40.0)) + Gauss(rnd, 1.5);
            rows.Add([load, disk + Gauss(rnd, 0.01), 55 + (0.4 * load) + Gauss(rnd, 0.5), 40 + (10 * load) + Gauss(rnd, 15), 20 + (4 * load) + Gauss(rnd, 6), load / 2 + Gauss(rnd, 0.3)]);
        }

        return rows;

        static double Gauss(Random rnd, double sd) => sd * Math.Sqrt(-2 * Math.Log(1 - rnd.NextDouble())) * Math.Cos(2 * Math.PI * rnd.NextDouble());
    }

    private static async Task<int> SendReadingsAsync(HttpClient agent, string[] features, List<double[]> rows, DateTimeOffset start, int from = 0, int count = int.MaxValue)
    {
        var added = 0;
        foreach (var chunk in rows.Select((r, i) => new AgentReading(start.AddSeconds(10 * i), r)).Skip(from).Take(count).Chunk(1000))
        {
            var response = await agent.PostAsJsonAsync("/api/agent/training/readings", new AgentReadingBatch(features, chunk, rows.Count), ApiFactory.Json);
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            added += (await response.Content.ReadFromJsonAsync<TrainingReadingsAck>(ApiFactory.Json))!.Added;
        }

        return added;
    }

    private static AgentTrainingRun Candidate(string[] features, List<double[]> rows, string? currentVersion = null)
    {
        var outcome = ModelTraining.TrainAndTest(features, rows);
        var now = DateTimeOffset.UtcNow;
        return new AgentTrainingRun(Guid.CreateVersion7(), now.AddSeconds(-3), now, AgentTrainingOutcomes.Candidate, "no model of this device's own readings runs yet", features,
            rows.Count, outcome.TrainingSamples, outcome.Holdout.Samples, outcome.Report.Components, outcome.Report.ExplainedVariance, outcome.Holdout.Threshold,
            outcome.Holdout.FalseAlarmRate, null, currentVersion,
            outcome.Baseline.ToDictionary(p => p.Key, p => new FeatureBaseline(p.Value.Mean, p.Value.Std, p.Value.Min, p.Value.Max, p.Value.HistogramEdges, p.Value.HistogramCounts)),
            Convert.ToBase64String(outcome.Onnx));
    }

    private async Task<T> InScopeAsync<T>(Func<IAutomaticTrainingService, Task<T>> action)
    {
        using var scope = _factory.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<IAutomaticTrainingService>());
    }

    private static async Task<TrainingRunDto> LatestRunAsync(HttpClient admin, Guid deviceId) =>
        (await admin.GetFromJsonAsync<PagedResult<TrainingRunDto>>($"/api/training/runs?deviceId={deviceId}", ApiFactory.Json))!.Items[0];

    private static async Task ReportAsync(HttpClient agent, DeploymentProgress progress)
    {
        var response = await agent.PostAsJsonAsync($"/api/agent/deployments/{progress.CampaignId}/progress", progress, ApiFactory.Json);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
    }

    private IReadOnlyList<PublishedCommand> Commands(Guid campaignId, string type) =>
        _factory.Services.GetRequiredService<InMemoryCommandPublisher>().Published
            .Where(p => p.Command.Type == type && (p.Command.Deploy?.CampaignId ?? p.Command.Rollback?.CampaignId) == campaignId).ToList();

    [DatabaseFact]
    public async Task A_device_model_is_rolled_out_by_itself_and_a_shared_model_waits_for_a_person()
    {
        var admin = await _factory.CreateAuthenticatedClientAsync();
        using var deviceA = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId);
        using var deviceB = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId);
        using var agentA = DeviceEnroller.DeviceClient(_factory, deviceA);
        using var agentB = DeviceEnroller.DeviceClient(_factory, deviceB);
        var features = FeaturesOf(Guid.NewGuid().ToString("N")[..8]);
        var start = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(-4).ToUnixTimeSeconds());
        var rowsA = Normal(1200, seed: 1, disk: 30);
        var rowsB = Normal(1200, seed: 2, disk: 80);

        // Readings: stored once, whatever is sent twice.
        Assert.Equal(1200, await SendReadingsAsync(agentA, features, rowsA, start));
        Assert.Equal(0, await SendReadingsAsync(agentA, features, rowsA, start, from: 100, count: 50));
        Assert.Equal(1200, await SendReadingsAsync(agentB, features, rowsB, start));
        var bad = await agentA.PostAsJsonAsync("/api/agent/training/readings", new AgentReadingBatch(["b", "a"], [new AgentReading(start, [1, 2])], 1), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode); // not in ordinal order

        var overview = (await admin.GetFromJsonAsync<TrainingOverviewDto>("/api/training/overview", ApiFactory.Json))!;
        var datasetA = Assert.Single(overview.Datasets, d => d.DeviceId == deviceA.DeviceId);
        Assert.Equal((1200L, 1200L, ModelTraining.SchemaKey(features)), (datasetA.SampleCount, datasetA.DeviceSampleCount ?? 0, datasetA.SchemaKey));
        Assert.Equal(start.AddSeconds(11990), datasetA.LastReadingAt);
        Assert.True(overview.Settings.Enabled && overview.Settings.AutoDeployDeviceModels);

        // Device A trained a model of its own; the platform registers it with approval of rollouts switched on.
        await db.ScalarAsync<int>($"update system_configurations set value = 'true' where key = '{SystemConfigKeys.ApprovalDeploymentsRequired}' returning 1");
        try
        {
            var first = Candidate(features, rowsA);
            var sent = await agentA.PostAsJsonAsync("/api/agent/training/runs", first, ApiFactory.Json);
            Assert.True(sent.StatusCode == HttpStatusCode.OK, await sent.Content.ReadAsStringAsync());
            Assert.Equal(nameof(TrainingRunStatus.Received), (await sent.Content.ReadFromJsonAsync<TrainingRunAck>(ApiFactory.Json))!.Status);
            await agentA.PostAsJsonAsync("/api/agent/training/runs", first, ApiFactory.Json); // sent again after a lost answer

            Assert.Equal(1, await InScopeAsync(t => t.RegisterReceivedAsync(CancellationToken.None)));
            var runs = (await admin.GetFromJsonAsync<PagedResult<TrainingRunDto>>($"/api/training/runs?deviceId={deviceA.DeviceId}", ApiFactory.Json))!;
            var run = Assert.Single(runs.Items);
            Assert.True(run.Status == TrainingRunStatus.Deploying, run.Reason);
            Assert.Equal((TrainingScope.Device, TrainingLocation.Device, AutomaticTrainingService.DeviceModelName(deviceA.DeviceCode), "1.0.1"), (run.Scope, run.TrainedOn, run.ModelName, run.ModelVersion));
            var campaign = (await admin.GetFromJsonAsync<CampaignDto>($"/api/deployments/{run.CampaignId}", ApiFactory.Json))!;
            Assert.Contains(campaign.Status, new[] { CampaignStatus.InProgress, CampaignStatus.Canary }); // started without waiting for approval
            var deploy = Assert.Single(Commands(campaign.Id, CommandTypes.Deploy));
            Assert.Equal(deviceA.DeviceId, deploy.DeviceId);

            // The model tested well but fails on the device: it is rolled back, the device keeps what it had.
            var target = deploy.Command.Deploy!;
            await ReportAsync(agentA, new DeploymentProgress(campaign.Id, target.TargetId, ProgressStatus.Failed, "health_check_failed", "output not finite", 9, null, DateTimeOffset.UtcNow));
            foreach (var rollback in Commands(campaign.Id, CommandTypes.Rollback))
            {
                await ReportAsync(agentA, new DeploymentProgress(campaign.Id, rollback.Command.Rollback!.TargetId, ProgressStatus.RolledBack, null, "rolled back", null, null, DateTimeOffset.UtcNow));
            }

            Assert.Equal(1, await InScopeAsync(t => t.TrackRolloutsAsync(CancellationToken.None)));
            run = (await admin.GetFromJsonAsync<TrainingRunDto>($"/api/training/runs/{run.Id}", ApiFactory.Json))!;
            Assert.Equal(TrainingRunStatus.RolledBack, run.Status);

            // The same model again (trained on the same readings): nothing new to roll out.
            await agentA.PostAsJsonAsync("/api/agent/training/runs", first with { RunId = Guid.CreateVersion7() }, ApiFactory.Json);
            await InScopeAsync(t => t.RegisterReceivedAsync(CancellationToken.None));
            var same = await LatestRunAsync(admin, deviceA.DeviceId);
            Assert.Equal(TrainingRunStatus.Rejected, same.Status);
            Assert.StartsWith("Nothing new", same.Reason, StringComparison.Ordinal);

            // The next one arrives on the device and is healthy there.
            var second = Candidate(features, [.. rowsA, .. Normal(300, seed: 5, disk: 30)]); // a day later: more readings, another model
            await agentA.PostAsJsonAsync("/api/agent/training/runs", second, ApiFactory.Json);
            await InScopeAsync(t => t.RegisterReceivedAsync(CancellationToken.None));
            run = await LatestRunAsync(admin, deviceA.DeviceId);
            Assert.Equal(("1.0.2", TrainingRunStatus.Deploying), (run.ModelVersion, run.Status));
            var deploy2 = Assert.Single(Commands(run.CampaignId!.Value, CommandTypes.Deploy)).Command.Deploy!;
            foreach (var status in new[] { ProgressStatus.Downloading, ProgressStatus.Verifying, ProgressStatus.Installing, ProgressStatus.Healthy })
            {
                await ReportAsync(agentA, new DeploymentProgress(run.CampaignId.Value, deploy2.TargetId, status, null, null, 9, status == ProgressStatus.Healthy ? deploy2.VersionId : null, DateTimeOffset.UtcNow));
            }

            // (The health window of the rollout is not waited for here.)
            await db.ScalarAsync<int>($"update deployment_campaigns set status = 'Successful' where id = '{run.CampaignId}' returning 1");
            Assert.Equal(1, await InScopeAsync(t => t.TrackRolloutsAsync(CancellationToken.None)));
            run = await LatestRunAsync(admin, deviceA.DeviceId);
            Assert.Equal(TrainingRunStatus.Deployed, run.Status);
            Assert.True((await admin.GetFromJsonAsync<TrainingOverviewDto>("/api/training/overview", ApiFactory.Json))!.Datasets.Single(d => d.DeviceId == deviceA.DeviceId).OwnModel);

            // Devices that send a run without a model, or one that says it kept its model: recorded, nothing registered.
            var kept = second with { RunId = Guid.CreateVersion7(), Outcome = AgentTrainingOutcomes.Kept, ModelBase64 = null, Baseline = null, Reason = "the model in use still fits" };
            var keptAck = await agentA.PostAsJsonAsync("/api/agent/training/runs", kept, ApiFactory.Json);
            Assert.Equal(nameof(TrainingRunStatus.Kept), (await keptAck.Content.ReadFromJsonAsync<TrainingRunAck>(ApiFactory.Json))!.Status);
            var noModel = second with { RunId = Guid.CreateVersion7(), ModelBase64 = null };
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await agentA.PostAsJsonAsync("/api/agent/training/runs", noModel, ApiFactory.Json)).StatusCode);

            // Devices A and B have the same readings: one shared model, trained here, without the disk level that only describes the machine.
            overview = (await admin.GetFromJsonAsync<TrainingOverviewDto>("/api/training/overview", ApiFactory.Json))!;
            var group = Assert.Single(overview.SharedGroups, g => g.SchemaKey == ModelTraining.SchemaKey(features));
            Assert.True(group.Ready);
            Assert.Equal(new[] { deviceA.DeviceCode, deviceB.DeviceCode }.Order(StringComparer.Ordinal), group.DeviceCodes);
            var trained = await admin.PostAsync($"/api/training/shared/{group.GroupKey}/train", null);
            Assert.True(trained.IsSuccessStatusCode, await trained.Content.ReadAsStringAsync());
            var shared = Assert.Single((await trained.Content.ReadFromJsonAsync<SharedTrainingResultDto>(ApiFactory.Json))!.Runs);
            Assert.True(shared.Status == TrainingRunStatus.AwaitingApproval, shared.Reason);
            Assert.Equal((TrainingScope.Shared, TrainingLocation.Platform, null), (shared.Scope, shared.TrainedOn, shared.DeviceId));
            Assert.Equal(["disk_used_pct"], shared.LeftOut);
            Assert.DoesNotContain("disk_used_pct", shared.Features);
            Assert.Equal(2, shared.DeviceResults.Count(r => r.Fits));
            Assert.StartsWith("shared-", shared.ModelName, StringComparison.Ordinal);

            // A person distributes it; the rollout then waits for approval like any other.
            var distributed = await admin.PostAsync($"/api/training/runs/{shared.Id}/distribute", null);
            Assert.True(distributed.IsSuccessStatusCode, await distributed.Content.ReadAsStringAsync());
            var sharedCampaign = (await distributed.Content.ReadFromJsonAsync<CampaignDto>(ApiFactory.Json))!;
            Assert.Equal(CampaignStatus.Draft, sharedCampaign.Status); // started by a person, after approval
            shared = (await admin.GetFromJsonAsync<TrainingRunDto>($"/api/training/runs/{shared.Id}", ApiFactory.Json))!;
            Assert.Equal((TrainingRunStatus.Deploying, sharedCampaign.Id), (shared.Status, shared.CampaignId));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostAsync($"/api/training/runs/{shared.Id}/distribute", null)).StatusCode); // only once
            Assert.True(await db.ScalarAsync<long>($"select count(*) from audit_logs where action = 'training.distribute' and entity_id = '{shared.Id}'") == 1);
        }
        finally
        {
            await db.ScalarAsync<int>($"update system_configurations set value = 'false' where key = '{SystemConfigKeys.ApprovalDeploymentsRequired}' returning 1");
        }

        // Who may call: devices only for their readings, signed-in people only for the overview.
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.PostAsJsonAsync("/api/agent/training/readings", new AgentReadingBatch(features, [], 0), ApiFactory.Json)).StatusCode);
        using var anonymous = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/training/overview")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await agentA.GetAsync("/api/training/overview")).StatusCode);
    }
}
