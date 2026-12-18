using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using EdgeAI.Application.Common;
using EdgeAI.Application.Devices;
using EdgeAI.Application.Models;
using EdgeAI.Application.Notifications;
using EdgeAI.Application.Telemetry;
using EdgeAI.API.Controllers;
using EdgeAI.Domain.Enums;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.DependencyInjection;

namespace EdgeAI.API.Tests;

[Collection(ApiCollection.Name)]
public sealed class TelemetryApiTests(TestDatabase db) : IDisposable
{
    private readonly ApiFactory _factory = new(db);

    public void Dispose() => _factory.Dispose();

    [DatabaseFact]
    public async Task Batches_are_stored_once_and_invalid_windows_are_rejected_without_blocking_the_rest()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        using var device = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId);
        using var agent = DeviceEnroller.DeviceClient(_factory, device);
        var (modelId, version) = await UploadVersionAsync(admin);
        var now = DateTimeOffset.UtcNow;
        var good = Window(version.Id, now.AddSeconds(-30), success: 95, failure: 5, latency: 10);
        var unknownModel = Window(Guid.CreateVersion7(), now.AddSeconds(-20), success: 10);
        var inconsistent = Window(version.Id, now.AddSeconds(-20), success: 10) with { InferenceCount = 11 };
        var future = Window(version.Id, now.AddHours(3), success: 100, latency: 30);

        var ack = await PostAsync(agent, good, unknownModel, inconsistent, future);
        Assert.Equal((2, 0), (ack.Stored, ack.Duplicates));
        Assert.Equal(new[] { good.BatchId, future.BatchId }.Order(), ack.AcceptedIds.Order());
        Assert.Equal(new[] { unknownModel.BatchId, inconsistent.BatchId }.Order(), ack.RejectedIds!.Order());

        // A lost acknowledgement makes the agent send the same ids again.
        var again = await PostAsync(agent, good, future);
        Assert.Equal((0, 2, 2), (again.Stored, again.Duplicates, again.AcceptedIds.Count));
        Assert.Null(again.RejectedIds);

        var view = (await admin.GetFromJsonAsync<VersionTelemetryDto>($"/api/telemetry/models/{modelId}/versions/{version.Id}", ApiFactory.Json))!;
        Assert.Equal((200L, 5L, 0.025), (view.Summary.Inferences, view.Summary.Failures, view.Summary.ErrorRate));
        Assert.InRange(view.Summary.LatencyAvgMs, 20.2, 20.3); // (95*10 + 100*30) / 195
        Assert.Equal(device.DeviceCode, Assert.Single(view.Devices).DeviceCode);
        Assert.Equal(200L, view.Series.Sum(p => p.Inferences));
        Assert.Equal(0L, await db.ScalarAsync<long>($"select count(*) from inference_telemetry where device_id = '{device.DeviceId}' and window_end > now() + interval '1 minute'"));

        var missing = await admin.GetAsync($"/api/telemetry/models/{Guid.NewGuid()}/versions/{version.Id}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [DatabaseFact]
    public async Task Upload_needs_a_device_certificate_and_views_need_the_permission()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        using var anonymous = _factory.CreateClient();
        var batch = new InferenceTelemetryBatch([Window(Guid.CreateVersion7(), DateTimeOffset.UtcNow, 1)]);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/telemetry/inference", batch, ApiFactory.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.PostAsJsonAsync("/api/telemetry/inference", batch, ApiFactory.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/telemetry/dashboard")).StatusCode);

        using var device = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId);
        using var agent = DeviceEnroller.DeviceClient(_factory, device);
        Assert.Equal(HttpStatusCode.Unauthorized, (await agent.GetAsync("/api/telemetry/dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await agent.PostAsJsonAsync("/api/telemetry/inference", new InferenceTelemetryBatch([]), ApiFactory.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/telemetry/dashboard?range=5y")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync($"/api/telemetry/devices/{device.DeviceId}?bucketSeconds=0")).StatusCode);
    }

    [DatabaseFact]
    public async Task Buffered_samples_arrive_later_and_the_delay_is_visible()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        using var device = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId);
        using var agent = DeviceEnroller.DeviceClient(_factory, device);
        var now = DateTimeOffset.UtcNow;
        // Ten minutes offline, then the buffer is sent in one go.
        var samples = Enumerable.Range(0, 20).Select(i => Sample(now.AddMinutes(-10).AddSeconds(30 * i), cpu: 40, buffered: i)).ToList();
        var ack = await PostSamplesAsync(agent, samples);
        Assert.Equal((20, 0), (ack.Stored, ack.Duplicates));
        Assert.Equal((0, 20), ((await PostSamplesAsync(agent, samples)) is { } second ? (second.Stored, second.Duplicates) : default));

        var view = (await admin.GetFromJsonAsync<DeviceTelemetryDto>($"/api/telemetry/devices/{device.DeviceId}?bucketSeconds=60", ApiFactory.Json))!;
        Assert.Equal(20, view.Resources.Sum(r => r.Samples));
        Assert.True(view.Resources[0].MaxUploadDelaySeconds > 500, $"delay {view.Resources[0].MaxUploadDelaySeconds}");
        Assert.All(view.Resources, r => Assert.Equal((40d, 50d, 25d), (r.CpuPercent, r.MemoryPercent, r.DiskPercent)));
        var health = (await admin.GetFromJsonAsync<DeviceHealthDto>($"/api/devices/{device.DeviceId}/health", ApiFactory.Json))!;
        Assert.True(health.Online);
        Assert.NotNull(health.Resources);
    }

    [DatabaseFact]
    public async Task Dashboard_reports_the_twelve_kpis_savings_errors_and_streams_updates()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        using var device = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId);
        using var agent = DeviceEnroller.DeviceClient(_factory, device);
        var (modelId, version) = await UploadVersionAsync(admin);
        var now = DateTimeOffset.UtcNow;
        await PostSamplesAsync(agent, [Sample(now, cpu: 30)]);
        await PostAsync(agent, Window(version.Id, now.AddSeconds(-20), success: 90, failure: 10, latency: 12) with
        {
            BytesRawInput = 100_000, BytesUploaded = 4_000, ErrorSamples = [new ErrorSample("inference_failed", "tensor shape mismatch", 10)],
        });

        var dashboard = (await admin.GetFromJsonAsync<DashboardDto>("/api/telemetry/dashboard?range=24h", ApiFactory.Json))!;
        var k = dashboard.Kpis;
        Assert.Equal(await db.ScalarAsync<long>("select count(*) from devices"), k.TotalDevices);
        Assert.Equal(k.TotalDevices, k.OnlineDevices + k.OfflineDevices);
        Assert.True(k.OnlineDevices >= 1 && k.TotalModels >= 1 && k.TotalInferenceRequests >= 100 && k.AverageInferenceLatencyMs > 0 && k.ModelErrorRate > 0);
        Assert.Equal(await db.ScalarAsync<long>("select count(*) from model_versions where status = 'Released'"), k.ActiveModelVersions);
        Assert.Equal(await db.ScalarAsync<long>("select count(*) from deployment_campaigns where status = 'Successful'"), k.SuccessfulDeployments);
        Assert.Equal(await db.ScalarAsync<long>("select count(*) from deployment_campaigns where status in ('Failed','RolledBack')"), k.FailedDeployments);
        Assert.True(k.ActiveDeployments >= 0 && k.ResourceUtilization is { DevicesReporting: >= 1, CpuPercent: > 0, MemoryPercent: > 0, DiskPercent: > 0 });
        Assert.NotEmpty(dashboard.Trend);

        var savings = (await admin.GetFromJsonAsync<TransferSavingsReportDto>("/api/telemetry/transfer-savings", ApiFactory.Json))!;
        var mine = savings.Devices.Single(d => d.DeviceId == device.DeviceId).Savings;
        Assert.Equal((96d, true), (mine.ReductionPercent, mine.MeetsTarget));

        var errors = (await admin.GetFromJsonAsync<ErrorAnalysisDto>("/api/telemetry/errors", ApiFactory.Json))!;
        Assert.Contains(errors.ByCode, e => e is { Code: "inference_failed", Count: >= 10 });
        Assert.Contains(errors.ByDevice, e => e.Id == device.DeviceId && e.Failures == 10);
        Assert.Contains(errors.ByVersion, e => e.Id == version.Id && e.ErrorRate == 0.1);

        var model = (await admin.GetFromJsonAsync<ModelTelemetryDto>($"/api/telemetry/models/{modelId}", ApiFactory.Json))!;
        Assert.Equal((1, 100L), (Assert.Single(model.Versions).Devices, model.Summary.Inferences));

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var stream = await admin.GetStreamAsync("/api/telemetry/stream", timeout.Token);
        using var reader = new StreamReader(stream);
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal("event: dashboard", await reader.ReadLineAsync(timeout.Token));
            Assert.Contains("\"totalDevices\"", await reader.ReadLineAsync(timeout.Token), StringComparison.Ordinal);
            Assert.Equal(string.Empty, await reader.ReadLineAsync(timeout.Token));
        }

        using var anonymous = _factory.CreateClient();
        var metrics = await anonymous.GetStringAsync("/metrics");
        Assert.Contains("edgeai_inferences", metrics, StringComparison.Ordinal);
        var ca = (await admin.GetFromJsonAsync<DeviceCaDto>("/api/system/ca", ApiFactory.Json))!;
        Assert.True(ca.ActiveCertificates >= 1);
        Assert.DoesNotContain("PRIVATE", ca.ChainPem, StringComparison.Ordinal);
    }

    [DatabaseFact]
    public async Task Shifted_input_raises_drift_once_and_clears_when_the_input_returns_to_normal()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        using var steady = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId);
        using var drifting = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId);
        using var steadyAgent = DeviceEnroller.DeviceClient(_factory, steady);
        using var driftingAgent = DeviceEnroller.DeviceClient(_factory, drifting);
        var (modelId, version) = await UploadVersionAsync(admin);
        var now = DateTimeOffset.UtcNow;
        var expected = new FeatureStats(1000, 0, 1, -3, 3, [100, 400, 400, 100]); // the baseline distribution
        var shifted = new FeatureStats(1000, 2, 1, -1, 3, [0, 50, 250, 700]);

        await PostAsync(steadyAgent, Window(version.Id, now.AddSeconds(-40), 1000) with { InputStats = Stats(expected) });
        await DriftAsync();
        var overview = (await admin.GetFromJsonAsync<List<DriftMetricDto>>("/api/drift", ApiFactory.Json))!.Single(m => m.ModelVersionId == version.Id);
        Assert.Equal((DriftLevel.None, 0f, "f0"), (overview.Level, overview.Psi, overview.FeatureName));
        Assert.Equal(0, await AlertsAsync(version.Id));

        await PostAsync(driftingAgent, Window(version.Id, now.AddSeconds(-30), 1000) with { InputStats = Stats(shifted) });
        await DriftAsync();
        var alerts = (await admin.GetFromJsonAsync<List<DriftMetricDto>>("/api/drift/alerts", ApiFactory.Json))!.Where(m => m.ModelVersionId == version.Id).ToList();
        Assert.Contains(alerts, m => m.DeviceId == drifting.DeviceId && m.Level == DriftLevel.Critical);
        Assert.Contains(alerts, m => m.DeviceId is null);
        Assert.DoesNotContain(alerts, m => m.DeviceId == steady.DeviceId);
        var raised = await AlertsAsync(version.Id);
        Assert.InRange(raised, 1, 2);
        await DriftAsync();
        Assert.Equal(raised, await AlertsAsync(version.Id)); // the same level is not reported again

        await db.ScalarAsync<int>($"update inference_telemetry set window_start = now() - interval '2 hours', window_end = now() - interval '2 hours' where device_id = '{drifting.DeviceId}' returning 1");
        await PostAsync(driftingAgent, Window(version.Id, DateTimeOffset.UtcNow.AddSeconds(-15), 1000) with { InputStats = Stats(expected) });
        await DriftAsync();
        Assert.DoesNotContain((await admin.GetFromJsonAsync<List<DriftMetricDto>>("/api/drift/alerts", ApiFactory.Json))!, m => m.ModelVersionId == version.Id);
        var series = (await admin.GetFromJsonAsync<List<DriftMetricDto>>($"/api/drift/models/{modelId}", ApiFactory.Json))!;
        Assert.Equal(4, series.Count);
        Assert.All(series, m => Assert.Null(m.DeviceId));
        Assert.NotEqual(DriftLevel.None, series[1].Level);
        Assert.Equal(DriftLevel.None, series[^1].Level);
    }

    [DatabaseFact]
    public async Task Device_health_follows_telemetry_and_alerts_on_change_only()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        using var device = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId);
        using var agent = DeviceEnroller.DeviceClient(_factory, device);
        var now = DateTimeOffset.UtcNow;

        await PostSamplesAsync(agent, [Sample(now.AddSeconds(-50), cpu: 99), Sample(now.AddSeconds(-40), cpu: 98), Sample(now.AddSeconds(-30), cpu: 97)]);
        await HealthAsync();
        await HealthAsync();
        var sick = await GetDeviceAsync(admin, device.DeviceId);
        Assert.Equal((DeviceStatus.Error, DeviceHealth.Unhealthy), (sick.Status, sick.Health));
        Assert.Equal(1L, await db.ScalarAsync<long>($"select count(*) from notifications where type = 'device.health' and entity_id = '{device.DeviceId}' and severity = 'Critical'"));

        // Being seen again does not hide the problem; normal readings do.
        Assert.Equal(HttpStatusCode.NoContent, (await agent.GetAsync("/api/agent/ping")).StatusCode);
        Assert.Equal(DeviceStatus.Error, (await GetDeviceAsync(admin, device.DeviceId)).Status);
        await PostSamplesAsync(agent, [Sample(now.AddSeconds(-20), cpu: 20), Sample(now.AddSeconds(-10), cpu: 22), Sample(now, cpu: 21)]);
        await HealthAsync();
        var well = await GetDeviceAsync(admin, device.DeviceId);
        Assert.Equal((DeviceStatus.Online, DeviceHealth.Healthy), (well.Status, well.Health));

        await db.ScalarAsync<int>($"update devices set last_seen_at = now() - interval '10 minutes' where id = '{device.DeviceId}' returning 1");
        using (var scope = _factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IPresenceService>().SweepOfflineAsync(CancellationToken.None);
        }

        await HealthAsync();
        var gone = await GetDeviceAsync(admin, device.DeviceId);
        Assert.Equal((DeviceStatus.Offline, DeviceHealth.Unknown), (gone.Status, gone.Health));
        Assert.True(await db.ScalarAsync<long>($"select count(*) from notifications where type = 'device.offline' and message like '%{device.DeviceCode}%'") == 1);
    }

    [DatabaseFact]
    public async Task Retention_removes_only_old_telemetry()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        using var device = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId);
        using var agent = DeviceEnroller.DeviceClient(_factory, device);
        var now = DateTimeOffset.UtcNow;
        await PostSamplesAsync(agent, [Sample(now.AddDays(-40), cpu: 10), Sample(now.AddDays(-5), cpu: 10)]);
        using var scope = _factory.Services.CreateScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<IMonitoringService>().ApplyRetentionAsync(CancellationToken.None) >= 1);
        Assert.Equal(1L, await db.ScalarAsync<long>($"select count(*) from device_telemetry where device_id = '{device.DeviceId}'"));
    }

    internal static InferenceWindow Window(Guid versionId, DateTimeOffset start, int success, int failure = 0, float latency = 10) => new(
        Guid.CreateVersion7(), versionId, start, start.AddSeconds(10), success + failure, success, failure, 0, latency, latency, latency * 2, latency * 3, 10_000, 1_000, null, null, null);

    internal static DeviceSample Sample(DateTimeOffset at, float cpu, int buffered = 0) =>
        new(Guid.CreateVersion7(), at, cpu, 4096, 8192, 16384, 65536, 45, 3600, 1000, 2000, buffered, "0.1.0-test", null);

    private static Dictionary<string, FeatureStats> Stats(FeatureStats stats) => new() { ["f0"] = stats };

    private static async Task<TelemetryAck> PostAsync(HttpClient agent, params InferenceWindow[] windows)
    {
        var response = await agent.PostAsJsonAsync("/api/telemetry/inference", new InferenceTelemetryBatch(windows), ApiFactory.Json);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<TelemetryAck>(ApiFactory.Json))!;
    }

    private static async Task<TelemetryAck> PostSamplesAsync(HttpClient agent, IReadOnlyList<DeviceSample> samples)
    {
        var response = await agent.PostAsJsonAsync("/api/telemetry/device", new DeviceTelemetryBatch(samples), ApiFactory.Json);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<TelemetryAck>(ApiFactory.Json))!;
    }

    private async Task DriftAsync()
    {
        using var scope = _factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IMonitoringService>().EvaluateDriftAsync(CancellationToken.None);
    }

    private async Task HealthAsync()
    {
        using var scope = _factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IMonitoringService>().EvaluateDeviceHealthAsync(CancellationToken.None);
    }

    private async Task<long> AlertsAsync(Guid versionId) => await db.ScalarAsync<long>($"select count(*) from notifications where type = 'model.drift' and entity_id = '{versionId}'");

    private static async Task<DeviceHealthDto> GetDeviceAsync(HttpClient admin, Guid id) => (await admin.GetFromJsonAsync<DeviceHealthDto>($"/api/devices/{id}/health", ApiFactory.Json))!;

    internal static async Task<(Guid ModelId, ModelVersionDto Version)> UploadVersionAsync(HttpClient admin)
    {
        var create = await admin.PostAsJsonAsync("/api/models", new CreateModelRequest("tel-" + Guid.NewGuid().ToString("N")[..12], "telemetry test", "anomaly-detection"), ApiFactory.Json);
        var modelId = (await create.Content.ReadFromJsonAsync<ModelDto>(ApiFactory.Json))!.Id;
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(SyntheticModels.Onnx(Random.Shared.Next(64, 60_000)));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(content, "file", "model.onnx");
        form.Add(new StringContent("1.0.0"), "version");
        form.Add(new StringContent(SyntheticModels.InputSpec), "inputSpec");
        form.Add(new StringContent(SyntheticModels.OutputSpec), "outputSpec");
        form.Add(new StringContent(SyntheticModels.BaselineStats), "baselineStats");
        form.Add(new StringContent(SyntheticModels.GatewayX64ClassId.ToString()), "targetDeviceClassIds");
        var upload = await admin.PostAsync($"/api/models/{modelId}/versions", form);
        Assert.True(upload.StatusCode == HttpStatusCode.Created, await upload.Content.ReadAsStringAsync());
        return (modelId, (await upload.Content.ReadFromJsonAsync<ModelVersionDto>(ApiFactory.Json))!);
    }
}
