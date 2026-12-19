using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using EdgeAI.Application.Common;
using EdgeAI.Application.Deployments;
using EdgeAI.Application.Devices;
using EdgeAI.Application.Models;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Infrastructure.Messaging;
using EdgeAI.Shared.Agent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EdgeAI.API.Tests;

/// <summary>Campaigns driven through the real API; devices act on the commands captured by the in-memory publisher.</summary>
[Collection(ApiCollection.Name)]
public sealed class RolloutApiTests(TestDatabase db) : IDisposable
{
    private readonly ApiFactory _factory = new(db);

    public void Dispose() => _factory.Dispose();

    [DatabaseFact]
    public async Task Rollout_goes_to_ten_percent_then_to_the_whole_fleet()
    {
        using var fleet = await Fleet.CreateAsync(_factory, 10);
        var (_, v1) = await fleet.ReleaseAsync("1.0.0");
        var campaign = await fleet.CreateCampaignAsync(v1.Id, healthWindow: 1, minSamples: 10);
        Assert.Equal(CampaignStatus.Draft, campaign.Status);

        campaign = await fleet.ActAsync(campaign.Id, "start");
        Assert.Equal(CampaignStatus.Canary, campaign.Status);
        var canary = Assert.Single(campaign.Waves, w => w.Wave == DeploymentWave.Canary);
        Assert.Equal(1, canary.Total);
        Assert.Single(fleet.Commands(campaign.Id, CommandTypes.Deploy)); // nobody outside the canary was commanded

        await fleet.RunDeploysAsync(campaign.Id, ProgressStatus.Healthy);
        await fleet.AddInferencesAsync(campaign.Id, v1.Id, count: 100, failures: 1, p95: 12);
        Assert.Equal(CampaignStatus.Canary, (await fleet.GetAsync(campaign.Id)).Status); // window still open
        await Task.Delay(1100);
        await fleet.TickAsync();

        campaign = await fleet.GetAsync(campaign.Id);
        Assert.Equal(CampaignStatus.InProgress, campaign.Status);
        Assert.NotNull(campaign.CanaryPassedAt);
        Assert.Equal(10, fleet.Commands(campaign.Id, CommandTypes.Deploy).Count);

        await fleet.RunDeploysAsync(campaign.Id, ProgressStatus.Healthy);
        campaign = await fleet.GetAsync(campaign.Id);
        Assert.Equal(CampaignStatus.Successful, campaign.Status);
        Assert.NotNull(campaign.CompletedAt);

        var devices = (await fleet.Admin.GetFromJsonAsync<PagedResult<DeviceSummaryDto>>($"/api/devices?groupId={fleet.GroupId}&pageSize=50", ApiFactory.Json))!;
        Assert.All(devices.Items, d => Assert.Equal((v1.Id, DeviceStatus.Online), (d.CurrentModelVersionId, d.Status)));
        var history = (await fleet.Admin.GetFromJsonAsync<IReadOnlyList<HistoryEntryDto>>($"/api/deployments/{campaign.Id}/history", ApiFactory.Json))!;
        foreach (var expected in new[] { DeploymentEvents.CampaignCreated, DeploymentEvents.CampaignStarted, DeploymentEvents.CanaryStarted, DeploymentEvents.HealthEvaluated, DeploymentEvents.CampaignPromoted, DeploymentEvents.CampaignSucceeded })
        {
            Assert.Contains(history, h => h.EventType == expected);
        }

        Assert.True(await db.ScalarAsync<long>($"select count(*) from audit_logs where action = 'deployment.start' and entity_id = '{campaign.Id}'") == 1);
    }

    [DatabaseFact]
    public async Task Faulty_version_fails_the_canary_and_rolls_back_within_two_minutes()
    {
        using var fleet = await Fleet.CreateAsync(_factory, 10);
        var (modelId, v1) = await fleet.ReleaseAsync("1.0.0");
        await fleet.DeployEverywhereAsync(v1.Id);
        var (_, v2) = await fleet.ReleaseAsync("2.0.0", modelId);

        var campaign = await fleet.CreateCampaignAsync(v2.Id, canaryPercent: 20);
        await fleet.ActAsync(campaign.Id, "start");
        await fleet.RunDeploysAsync(campaign.Id, ProgressStatus.Failed, limit: 1);

        campaign = await fleet.GetAsync(campaign.Id);
        Assert.Equal(CampaignStatus.RollingBack, campaign.Status);
        var rollbacks = fleet.Commands(campaign.Id, CommandTypes.Rollback);
        Assert.Equal(2, rollbacks.Count); // both canary devices, including the one still downloading
        Assert.All(rollbacks, r => Assert.Equal(v1.Id, r.Command.Rollback!.ToVersionId));

        await fleet.RunRollbacksAsync(campaign.Id, ProgressStatus.RolledBack);
        campaign = await fleet.GetAsync(campaign.Id);
        Assert.Equal(CampaignStatus.RolledBack, campaign.Status);
        Assert.Contains("failed", campaign.FailureReason!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, fleet.Commands(campaign.Id, CommandTypes.Deploy).Count); // the other 8 devices never saw the faulty version

        var detail = (await fleet.Admin.GetFromJsonAsync<RollbackDetailDto>($"/api/rollbacks/{campaign.LatestRollbackId}", ApiFactory.Json))!;
        Assert.Equal((RollbackTrigger.Auto, RollbackStatus.Completed, 2, 0), (detail.Record.TriggerType, detail.Record.Status, detail.Record.DevicesRolledBack, detail.Record.DevicesFailed));
        Assert.True(detail.Record.WithinSla);
        Assert.InRange(detail.Record.DurationMs!.Value, 0, 120_000);
        Assert.Equal(10L, await db.ScalarAsync<long>($"select count(*) from devices d join device_group_mapping m on m.device_id = d.id where m.group_id = '{fleet.GroupId}' and d.current_model_version_id = '{v1.Id}' and d.status = 'Online'"));
        Assert.Equal(1L, await db.ScalarAsync<long>($"select count(*) from notifications where type = 'deployment.rolled_back' and entity_id = '{campaign.Id}'"));
    }

    [DatabaseFact]
    public async Task High_error_rate_in_telemetry_rolls_back_devices_that_reported_healthy()
    {
        using var fleet = await Fleet.CreateAsync(_factory, 2);
        var (_, v1) = await fleet.ReleaseAsync("1.0.0"); // first model ever: there is no previous version to restore
        var campaign = await fleet.CreateCampaignAsync(v1.Id, minSamples: 10);
        await fleet.ActAsync(campaign.Id, "start");
        await fleet.RunDeploysAsync(campaign.Id, ProgressStatus.Healthy);
        await fleet.AddInferencesAsync(campaign.Id, v1.Id, count: 100, failures: 40, p95: 12);
        await fleet.TickAsync();

        var command = Assert.Single(fleet.Commands(campaign.Id, CommandTypes.Rollback));
        Assert.Equal(Guid.Empty, command.Command.Rollback!.ToVersionId);
        await fleet.RunRollbacksAsync(campaign.Id, ProgressStatus.RolledBack);
        campaign = await fleet.GetAsync(campaign.Id);
        Assert.Equal(CampaignStatus.RolledBack, campaign.Status);
        Assert.Equal(HealthVerdictFail, campaign.LatestHealth!.Verdict.ToString());
        Assert.Contains("Error rate", campaign.FailureReason!, StringComparison.Ordinal);
        Assert.Equal(0L, await db.ScalarAsync<long>($"select count(*) from devices where current_model_version_id = '{v1.Id}'"));
    }

    private const string HealthVerdictFail = "Fail";

    [DatabaseFact]
    public async Task Lost_commands_are_sent_again_and_unacknowledged_rollbacks_are_counted_as_failed()
    {
        using var fleet = await Fleet.CreateAsync(_factory, 2);
        var (_, v1) = await fleet.ReleaseAsync("1.0.0");
        var campaign = await fleet.CreateCampaignAsync(v1.Id);
        await fleet.ActAsync(campaign.Id, "start");
        var first = Assert.Single(fleet.Commands(campaign.Id, CommandTypes.Deploy));

        // 30 s of silence: nothing is re-sent while the device is unreachable, one re-send once it is seen again.
        await db.ScalarAsync<int>($"update deployment_targets set updated_at = now() - interval '30 seconds', notified_at = now() - interval '30 seconds' where campaign_id = '{campaign.Id}' and status = 'Notified' returning 1");
        await db.ScalarAsync<int>($"update devices set last_seen_at = now() - interval '5 minutes' where id = '{first.DeviceId}' returning 1");
        await fleet.TickAsync();
        Assert.Single(fleet.Commands(campaign.Id, CommandTypes.Deploy));
        using (var agent = fleet.Client(first.DeviceId))
        {
            Assert.Equal(HttpStatusCode.NoContent, (await agent.GetAsync("/api/agent/ping")).StatusCode);
        }

        await fleet.TickAsync();
        Assert.Equal(2, fleet.Commands(campaign.Id, CommandTypes.Deploy).Count);

        // The device never answers the rollback: after the grace period the record closes as Failed, not as a success.
        await fleet.ActAsync(campaign.Id, "rollback", new RollbackRequest("operator decision"));
        await db.ScalarAsync<int>($"update rollback_history set started_at = now() - interval '2 hours' where campaign_id = '{campaign.Id}' returning 1");
        await fleet.TickAsync();
        campaign = await fleet.GetAsync(campaign.Id);
        var record = (await fleet.Admin.GetFromJsonAsync<RollbackDetailDto>($"/api/rollbacks/{campaign.LatestRollbackId}", ApiFactory.Json))!.Record;
        Assert.Equal((RollbackTrigger.Manual, RollbackStatus.Failed, 1), (record.TriggerType, record.Status, record.DevicesFailed));
    }

    [DatabaseFact]
    public async Task Device_offline_past_the_grace_period_installs_the_version_when_it_asks_for_its_target()
    {
        using var fleet = await Fleet.CreateAsync(_factory, 2);
        var (_, v1) = await fleet.ReleaseAsync("1.0.0");
        var (campaign, offline) = await SucceedWithOneDeviceOfflineAsync(fleet, v1.Id, whileRunning: async device =>
        {
            // While the campaign runs, a commanded device that asks gets the same deploy command again (lost message, platform restart).
            using var client = fleet.Client(device);
            var running = (await client.GetFromJsonAsync<DeviceCommand>("/api/agent/target", ApiFactory.Json))!;
            Assert.Equal(fleet.Commands(running.Deploy!.CampaignId, CommandTypes.Deploy).Single(c => c.DeviceId == device).Command.Deploy!.TargetId, running.Deploy.TargetId);
        });
        Assert.Equal("Skipped", await db.ScalarAsync<string>($"select status from deployment_targets where campaign_id = '{campaign.Id}' and device_id = '{offline}'"));

        using var agent = fleet.Client(offline);
        var response = await agent.GetAsync("/api/agent/target");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var deploy = (await response.Content.ReadFromJsonAsync<DeviceCommand>(ApiFactory.Json))!.Deploy!;
        Assert.Equal((campaign.Id, v1.Id), (deploy.CampaignId, deploy.VersionId));
        Assert.Equal("Notified", await db.ScalarAsync<string>($"select status from deployment_targets where id = '{deploy.TargetId}'"));
        var history = (await fleet.Admin.GetFromJsonAsync<IReadOnlyList<HistoryEntryDto>>($"/api/deployments/{campaign.Id}/history", ApiFactory.Json))!;
        Assert.Contains(history, h => h.EventType == DeploymentEvents.TargetCatchUp && h.TargetId == deploy.TargetId && h.FromStatus == "Skipped" && h.ToStatus == "Notified");

        // The package comes in pieces: a Range request gets 206 and only the bytes asked for; a plain request the whole file.
        using (var request = new HttpRequestMessage(HttpMethod.Get, deploy.DownloadUrl))
        {
            request.Headers.Range = new RangeHeaderValue(0, 9);
            using var piece = await agent.SendAsync(request);
            Assert.Equal(HttpStatusCode.PartialContent, piece.StatusCode);
            Assert.Equal(10, (await piece.Content.ReadAsByteArrayAsync()).Length);
            Assert.Equal(deploy.SizeBytes, piece.Content.Headers.ContentRange!.Length);
        }

        using (var whole = await agent.GetAsync(deploy.DownloadUrl))
        {
            Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
            Assert.Equal(deploy.SizeBytes, (await whole.Content.ReadAsByteArrayAsync()).LongLength);
        }

        foreach (var status in new[] { ProgressStatus.Downloading, ProgressStatus.Verifying, ProgressStatus.Installing, ProgressStatus.Healthy })
        {
            await fleet.ReportAsync(offline, new DeploymentProgress(campaign.Id, deploy.TargetId, status, null, null, 9, status == ProgressStatus.Healthy ? v1.Id : null, DateTimeOffset.UtcNow));
        }

        Assert.Equal("Healthy", await db.ScalarAsync<string>($"select status from deployment_targets where id = '{deploy.TargetId}'"));
        Assert.Equal(v1.Id.ToString(), await db.ScalarAsync<string>($"select current_model_version_id::text from devices where id = '{offline}'"));
        Assert.Equal(HttpStatusCode.NoContent, (await agent.GetAsync("/api/agent/target")).StatusCode);
        Assert.Equal(CampaignStatus.Successful, (await fleet.GetAsync(campaign.Id)).Status);
    }

    [DatabaseFact]
    public async Task No_catch_up_for_a_revoked_version_nor_for_a_device_left_out_for_maintenance()
    {
        using var fleet = await Fleet.CreateAsync(_factory, 3);
        var (modelId, v1) = await fleet.ReleaseAsync("1.0.0");
        var devices = (await fleet.Admin.GetFromJsonAsync<PagedResult<DeviceSummaryDto>>($"/api/devices?groupId={fleet.GroupId}&pageSize=50", ApiFactory.Json))!.Items;
        var maintenance = devices[0].Id;
        await db.ScalarAsync<int>($"update devices set status = 'Maintenance' where id = '{maintenance}' returning 1");
        var (campaign, offline) = await SucceedWithOneDeviceOfflineAsync(fleet, v1.Id);
        await db.ScalarAsync<int>($"update devices set status = 'Online' where id = '{maintenance}' returning 1");

        // Skipped without a command because an operator had it in maintenance: that choice stands.
        using (var client = fleet.Client(maintenance))
        {
            Assert.Equal(HttpStatusCode.NoContent, (await client.GetAsync("/api/agent/target")).StatusCode);
        }

        // Missed while offline, but the version has been revoked since: nothing to install.
        (await fleet.Admin.PostAsJsonAsync($"/api/models/{modelId}/versions/{v1.Id}/revoke", new EdgeAI.API.Controllers.RevokeVersionRequest("found faulty after the campaign"), ApiFactory.Json)).EnsureSuccessStatusCode();
        using (var client = fleet.Client(offline))
        {
            Assert.Equal(HttpStatusCode.NoContent, (await client.GetAsync("/api/agent/target")).StatusCode);
        }

        Assert.Equal("Skipped", await db.ScalarAsync<string>($"select status from deployment_targets where campaign_id = '{campaign.Id}' and device_id = '{offline}'"));
    }

    [DatabaseFact]
    public async Task Device_that_lost_its_model_gets_the_version_of_its_last_successful_rollout_again()
    {
        using var fleet = await Fleet.CreateAsync(_factory, 10);
        var (modelId, v1) = await fleet.ReleaseAsync("1.0.0");
        await fleet.DeployEverywhereAsync(v1.Id);

        // A later version failed its canary and was rolled back: the newest campaign of every device is not the one it runs.
        var (_, v2) = await fleet.ReleaseAsync("2.0.0", modelId);
        var faulty = await fleet.CreateCampaignAsync(v2.Id, canaryPercent: 20);
        await fleet.ActAsync(faulty.Id, "start");
        await fleet.RunDeploysAsync(faulty.Id, ProgressStatus.Failed, limit: 1);
        await fleet.RunRollbacksAsync(faulty.Id, ProgressStatus.RolledBack);
        Assert.Equal(CampaignStatus.RolledBack, (await fleet.GetAsync(faulty.Id)).Status);

        var canary = fleet.Commands(faulty.Id, CommandTypes.Deploy).Select(c => c.DeviceId).ToHashSet();
        var devices = (await fleet.Admin.GetFromJsonAsync<PagedResult<DeviceSummaryDto>>($"/api/devices?groupId={fleet.GroupId}&pageSize=50", ApiFactory.Json))!.Items;
        var device = devices.First(d => !canary.Contains(d.Id)).Id;
        using var agent = fleet.Client(device);

        // A device that runs its model has nothing to do. One that was set up again says that it runs none and gets the version back.
        Assert.Equal(HttpStatusCode.NoContent, (await agent.GetAsync("/api/agent/target")).StatusCode);
        var response = await agent.GetAsync("/api/agent/target?running=none");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var deploy = (await response.Content.ReadFromJsonAsync<DeviceCommand>(ApiFactory.Json))!.Deploy!;
        Assert.Equal(v1.Id, deploy.VersionId);
        Assert.NotEqual(faulty.Id, deploy.CampaignId);
        using (var whole = await agent.GetAsync(deploy.DownloadUrl))
        {
            Assert.Equal(deploy.SizeBytes, (await whole.Content.ReadAsByteArrayAsync()).LongLength);
        }

        // It asks every minute until the model runs: the target stays Healthy and the history gets one note, not one per question.
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync("/api/agent/target?running=none")).StatusCode);
        foreach (var status in new[] { ProgressStatus.Downloading, ProgressStatus.Verifying, ProgressStatus.Installing, ProgressStatus.Healthy })
        {
            await fleet.ReportAsync(device, new DeploymentProgress(deploy.CampaignId, deploy.TargetId, status, null, null, 9, status == ProgressStatus.Healthy ? v1.Id : null, DateTimeOffset.UtcNow));
        }

        Assert.Equal("Healthy", await db.ScalarAsync<string>($"select status from deployment_targets where id = '{deploy.TargetId}'"));
        Assert.Equal(1L, await db.ScalarAsync<long>($"select count(*) from deployment_history where target_id = '{deploy.TargetId}' and event_type = '{DeploymentEvents.TargetRestore}'"));
        Assert.Equal(CampaignStatus.Successful, (await fleet.GetAsync(deploy.CampaignId)).Status);
        Assert.Equal(v1.Id.ToString(), await db.ScalarAsync<string>($"select current_model_version_id::text from devices where id = '{device}'"));

        // Nothing to restore: a device in maintenance, and a version that has been revoked since.
        await db.ScalarAsync<int>($"update devices set status = 'Maintenance' where id = '{device}' returning 1");
        Assert.Equal(HttpStatusCode.NoContent, (await agent.GetAsync("/api/agent/target?running=none")).StatusCode);
        await db.ScalarAsync<int>($"update devices set status = 'Online' where id = '{device}' returning 1");
        (await fleet.Admin.PostAsJsonAsync($"/api/models/{modelId}/versions/{v1.Id}/revoke", new EdgeAI.API.Controllers.RevokeVersionRequest("found faulty after the rollout"), ApiFactory.Json)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NoContent, (await agent.GetAsync("/api/agent/target?running=none")).StatusCode);
    }

    /// <summary>
    /// Every reachable device installs the version; one never answers and is not seen for longer than the 30-minute offline grace,
    /// so the campaign succeeds with that device Skipped. Returns the campaign and the device that missed it.
    /// </summary>
    private async Task<(CampaignDto Campaign, Guid Offline)> SucceedWithOneDeviceOfflineAsync(Fleet fleet, Guid versionId, Func<Guid, Task>? whileRunning = null)
    {
        var campaign = await fleet.CreateCampaignAsync(versionId, canaryPercent: 100, healthWindow: 1, minSamples: 0);
        await fleet.ActAsync(campaign.Id, "start");
        var commands = fleet.Commands(campaign.Id, CommandTypes.Deploy);
        var offline = commands[^1].DeviceId;
        if (whileRunning is not null)
        {
            await whileRunning(offline);
        }

        await fleet.RunDeploysAsync(campaign.Id, ProgressStatus.Healthy, limit: commands.Count - 1);
        await db.ScalarAsync<int>($"update deployment_targets set notified_at = now() - interval '2 hours', updated_at = now() - interval '2 hours' where campaign_id = '{campaign.Id}' and device_id = '{offline}' returning 1");
        await db.ScalarAsync<int>($"update devices set last_seen_at = now() - interval '3 hours' where id = '{offline}' returning 1");
        await Task.Delay(1100);
        await fleet.TickAsync();
        campaign = await fleet.GetAsync(campaign.Id);
        Assert.True(campaign.Status == CampaignStatus.Successful, $"{campaign.Status}: {campaign.FailureReason}");
        return (campaign, offline);
    }

    [DatabaseFact]
    public async Task Slow_install_does_not_consume_the_health_window_but_a_stuck_one_fails()
    {
        using var fleet = await Fleet.CreateAsync(_factory, 2);
        var (_, v1) = await fleet.ReleaseAsync("1.0.0");
        var campaign = await fleet.CreateCampaignAsync(v1.Id, healthWindow: 1);
        await fleet.ActAsync(campaign.Id, "start");
        await Task.Delay(1200);
        await fleet.TickAsync();
        Assert.Equal(CampaignStatus.Canary, (await fleet.GetAsync(campaign.Id)).Status);

        await fleet.RunDeploysAsync(campaign.Id, ProgressStatus.Installed);
        await db.ScalarAsync<int>($"update deployment_targets set notified_at = now() - interval '31 minutes' where campaign_id = '{campaign.Id}' and status = 'Installed' returning 1");
        await fleet.TickAsync();
        campaign = await fleet.GetAsync(campaign.Id);
        Assert.Equal(CampaignStatus.RollingBack, campaign.Status);
        Assert.Single(fleet.Commands(campaign.Id, CommandTypes.Rollback));
    }

    [DatabaseFact]
    public async Task Guards_reject_incompatible_unreleased_overlapping_and_illegal_actions()
    {
        using var fleet = await Fleet.CreateAsync(_factory, 2);
        var (_, v1) = await fleet.ReleaseAsync("1.0.0");
        var campaign = await fleet.CreateCampaignAsync(v1.Id);

        // Zero limits and autoRollback=false are stored as given, not replaced by the column defaults.
        var strict = await fleet.Admin.PostAsJsonAsync("/api/deployments", new CreateCampaignRequest("strict", null, v1.Id, [fleet.GroupId], MaxErrorRate: 0m, MinInferenceSamples: 0, AutoRollback: false, OfflineGraceMinutes: 0), ApiFactory.Json);
        var stored = (await strict.Content.ReadFromJsonAsync<CampaignDto>(ApiFactory.Json))!;
        Assert.Equal((0m, 0, false, 0), (stored.MaxErrorRate, stored.MinInferenceSamples, stored.AutoRollback, stored.OfflineGraceMinutes));

        using var anonymous = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync($"/api/deployments/{campaign.Id}/start", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await fleet.Admin.PostAsync($"/api/deployments/{campaign.Id}/promote", null)).StatusCode);

        var started = await fleet.ActAsync(campaign.Id, "start");
        Assert.Equal(CampaignStatus.Canary, started.Status);
        Assert.Equal(CampaignStatus.Paused, (await fleet.ActAsync(campaign.Id, "pause")).Status);
        Assert.Equal(CampaignStatus.Canary, (await fleet.ActAsync(campaign.Id, "resume")).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await fleet.Admin.PostAsync($"/api/deployments/{campaign.Id}/cancel", null)).StatusCode);

        // The same devices cannot be in two active campaigns.
        var overlapping = await fleet.CreateCampaignAsync(v1.Id);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await fleet.Admin.PostAsync($"/api/deployments/{overlapping.Id}/start", null)).StatusCode);
        Assert.Equal(CampaignStatus.Cancelled, (await fleet.ActAsync(overlapping.Id, "cancel")).Status);

        // An x64-only version is refused for a group that contains an ARM64 gateway.
        using var arm = await DeviceEnroller.EnrolAsync(_factory, fleet.Admin, SyntheticModels.GatewayArm64ClassId, groupId: fleet.GroupId);
        var incompatible = await fleet.Admin.PostAsJsonAsync("/api/deployments", new CreateCampaignRequest("incompatible", null, v1.Id, [fleet.GroupId]), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, incompatible.StatusCode);
        Assert.Contains(arm.DeviceCode, await incompatible.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var (_, draft) = await fleet.ReleaseAsync("3.0.0", release: false);
        var unreleased = await fleet.Admin.PostAsJsonAsync("/api/deployments", new CreateCampaignRequest("unreleased", null, draft.Id, [fleet.GroupId]), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unreleased.StatusCode);
    }

    [DatabaseFact]
    public async Task Stream_sends_a_snapshot_and_live_changes()
    {
        using var fleet = await Fleet.CreateAsync(_factory, 1);
        var (_, v1) = await fleet.ReleaseAsync("1.0.0");
        var campaign = await fleet.CreateCampaignAsync(v1.Id);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var stream = await fleet.Admin.GetStreamAsync($"/api/deployments/{campaign.Id}/stream", timeout.Token);
        using var reader = new StreamReader(stream);
        Assert.Equal("event: snapshot", await reader.ReadLineAsync(timeout.Token));

        await fleet.ActAsync(campaign.Id, "start");
        string? line;
        do
        {
            line = await reader.ReadLineAsync(timeout.Token);
        }
        while (line is not null && line != "event: campaign");
        Assert.Equal("event: campaign", line);
        Assert.Contains("\"Canary\"", await reader.ReadLineAsync(timeout.Token), StringComparison.Ordinal);
    }

    /// <summary>A group of enrolled x64 gateways that answer commands over the mTLS agent endpoints.</summary>
    private sealed class Fleet : IDisposable
    {
        private readonly ApiFactory _factory;
        private readonly Dictionary<Guid, EnrolledDevice> _devices = [];
        private readonly HashSet<Guid> _handled = [];

        private Fleet(ApiFactory factory, HttpClient admin, Guid groupId)
        {
            _factory = factory;
            Admin = admin;
            GroupId = groupId;
        }

        public HttpClient Admin { get; }
        public Guid GroupId { get; }

        public static async Task<Fleet> CreateAsync(ApiFactory factory, int size)
        {
            var admin = await factory.CreateAuthenticatedClientAsync();
            var response = await admin.PostAsJsonAsync("/api/device-groups", new CreateDeviceGroupRequest("fleet-" + Guid.NewGuid().ToString("N")[..12], null), ApiFactory.Json);
            var group = (await response.Content.ReadFromJsonAsync<DeviceGroupDto>(ApiFactory.Json))!;
            var fleet = new Fleet(factory, admin, group.Id);
            for (var i = 0; i < size; i++)
            {
                var device = await DeviceEnroller.EnrolAsync(factory, admin, SyntheticModels.GatewayX64ClassId, groupId: group.Id);
                fleet._devices[device.DeviceId] = device;
            }

            return fleet;
        }

        public HttpClient Client(Guid deviceId) => DeviceEnroller.DeviceClient(_factory, _devices[deviceId]);

        public async Task<(Guid ModelId, ModelVersionDto Version)> ReleaseAsync(string versionNumber, Guid? modelId = null, bool release = true)
        {
            if (modelId is null)
            {
                var create = await Admin.PostAsJsonAsync("/api/models", new CreateModelRequest("roll-" + Guid.NewGuid().ToString("N")[..12], "rollout test", "anomaly-detection"), ApiFactory.Json);
                modelId = (await create.Content.ReadFromJsonAsync<ModelDto>(ApiFactory.Json))!.Id;
            }

            using var form = new MultipartFormDataContent();
            var content = new ByteArrayContent(SyntheticModels.Onnx(Random.Shared.Next(64, 60_000)));
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            form.Add(content, "file", "model.onnx");
            form.Add(new StringContent(versionNumber), "version");
            form.Add(new StringContent(SyntheticModels.InputSpec), "inputSpec");
            form.Add(new StringContent(SyntheticModels.OutputSpec), "outputSpec");
            form.Add(new StringContent(SyntheticModels.GatewayX64ClassId.ToString()), "targetDeviceClassIds");
            var upload = await Admin.PostAsync($"/api/models/{modelId}/versions", form);
            Assert.True(upload.StatusCode == HttpStatusCode.Created, await upload.Content.ReadAsStringAsync());
            var version = (await upload.Content.ReadFromJsonAsync<ModelVersionDto>(ApiFactory.Json))!;
            if (release)
            {
                (await Admin.PostAsync($"/api/models/{modelId}/versions/{version.Id}/package", null)).EnsureSuccessStatusCode();
                (await Admin.PostAsJsonAsync($"/api/models/{modelId}/sign", new VersionIdRequest(version.Id), ApiFactory.Json)).EnsureSuccessStatusCode();
                (await Admin.PostAsJsonAsync($"/api/models/{modelId}/verify", new VersionIdRequest(version.Id), ApiFactory.Json)).EnsureSuccessStatusCode();
                (await Admin.PostAsync($"/api/models/{modelId}/versions/{version.Id}/release", null)).EnsureSuccessStatusCode();
            }

            return (modelId.Value, version);
        }

        public async Task<CampaignDto> CreateCampaignAsync(Guid versionId, int canaryPercent = 10, int healthWindow = 60, int minSamples = 20)
        {
            var response = await Admin.PostAsJsonAsync("/api/deployments", new CreateCampaignRequest("c-" + Guid.NewGuid().ToString("N")[..8], null, versionId, [GroupId], canaryPercent, healthWindow, MinInferenceSamples: minSamples), ApiFactory.Json);
            Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<CampaignDto>(ApiFactory.Json))!;
        }

        public async Task<CampaignDto> ActAsync(Guid id, string action, object? body = null)
        {
            var response = await Admin.PostAsJsonAsync($"/api/deployments/{id}/{action}", body ?? new { }, ApiFactory.Json);
            Assert.True(response.IsSuccessStatusCode, $"{action}: {await response.Content.ReadAsStringAsync()}");
            return (await response.Content.ReadFromJsonAsync<CampaignDto>(ApiFactory.Json))!;
        }

        public async Task<CampaignDto> GetAsync(Guid id) => (await Admin.GetFromJsonAsync<CampaignDto>($"/api/deployments/{id}", ApiFactory.Json))!;

        public async Task TickAsync()
        {
            using var scope = _factory.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IRolloutOrchestrator>().TickAsync(CancellationToken.None);
        }

        public IReadOnlyList<PublishedCommand> Commands(Guid campaignId, string type) =>
            _factory.Services.GetRequiredService<InMemoryCommandPublisher>().Published
                .Where(p => p.Command.Type == type && (p.Command.Deploy?.CampaignId ?? p.Command.Rollback?.CampaignId) == campaignId).ToList();

        public async Task RunDeploysAsync(Guid campaignId, string outcome, int limit = int.MaxValue)
        {
            foreach (var item in Commands(campaignId, CommandTypes.Deploy).Where(c => _handled.Add(c.Command.CommandId)).Take(limit).ToList())
            {
                var deploy = item.Command.Deploy!;
                string[] steps = [ProgressStatus.Downloading, ProgressStatus.Verifying, ProgressStatus.Installing, outcome];
                foreach (var status in steps)
                {
                    var failed = status == ProgressStatus.Failed;
                    await ReportAsync(item.DeviceId, new DeploymentProgress(campaignId, deploy.TargetId, status, failed ? "health_check_failed" : null, failed ? "output not finite" : null, 9, status == ProgressStatus.Healthy ? deploy.VersionId : null, DateTimeOffset.UtcNow));
                }
            }
        }

        public async Task RunRollbacksAsync(Guid campaignId, string outcome)
        {
            foreach (var item in Commands(campaignId, CommandTypes.Rollback).Where(c => _handled.Add(c.Command.CommandId)).ToList())
            {
                var rollback = item.Command.Rollback!;
                Guid? active = rollback.ToVersionId == Guid.Empty ? null : rollback.ToVersionId;
                await ReportAsync(item.DeviceId, new DeploymentProgress(campaignId, rollback.TargetId, outcome, null, rollback.Reason, null, active, DateTimeOffset.UtcNow));
            }
        }

        public async Task DeployEverywhereAsync(Guid versionId)
        {
            var campaign = await CreateCampaignAsync(versionId, canaryPercent: 100, healthWindow: 1, minSamples: 0);
            await ActAsync(campaign.Id, "start");
            await RunDeploysAsync(campaign.Id, ProgressStatus.Healthy);
            await Task.Delay(1100);
            await TickAsync();
            campaign = await GetAsync(campaign.Id);
            Assert.True(campaign.Status == CampaignStatus.Successful, $"{campaign.Status}: {campaign.FailureReason}");
        }

        public async Task AddInferencesAsync(Guid campaignId, Guid versionId, int count, int failures, float p95)
        {
            using var scope = _factory.Services.CreateScope();
            var ctx = scope.ServiceProvider.GetRequiredService<EdgeAI.Infrastructure.Persistence.EdgeAiDbContext>();
            var deviceId = await ctx.DeploymentTargets.Where(t => t.CampaignId == campaignId && t.Status == TargetStatus.Healthy).Select(t => t.DeviceId).FirstAsync();
            // The device clock is an hour slow: canary health must still count what arrives now.
            var window = TelemetryApiTests.Window(versionId, DateTimeOffset.UtcNow.AddHours(-1), count - failures, failures) with { LatencyP95Ms = p95 };
            using var client = Client(deviceId);
            var response = await client.PostAsJsonAsync("/api/telemetry/inference", new InferenceTelemetryBatch([window]), ApiFactory.Json);
            Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        }

        public async Task ReportAsync(Guid deviceId, DeploymentProgress progress)
        {
            using var client = Client(deviceId);
            var response = await client.PostAsJsonAsync($"/api/agent/deployments/{progress.CampaignId}/progress", progress, ApiFactory.Json);
            Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        }

        public void Dispose()
        {
            foreach (var device in _devices.Values)
            {
                device.Dispose();
            }

            Admin.Dispose();
        }
    }
}
