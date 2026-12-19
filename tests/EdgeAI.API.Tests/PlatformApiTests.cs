using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EdgeAI.Application.Approvals;
using EdgeAI.Application.Common;
using EdgeAI.Application.Connectors;
using EdgeAI.Application.Deployments;
using EdgeAI.Application.Devices;
using EdgeAI.Application.Documents;
using EdgeAI.Application.Evaluations;
using EdgeAI.Application.Models;
using EdgeAI.Application.Notifications;
using EdgeAI.Application.Organisations;
using EdgeAI.Application.Reports;
using EdgeAI.Application.Reviews;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Application.Telemetry;
using EdgeAI.Application.Users;
using EdgeAI.Domain.Enums;
using EdgeAI.Infrastructure.Messaging;
using EdgeAI.Shared.Training;
using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Constants;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace EdgeAI.API.Tests;

/// <summary>Common modules: approval by a second person, organisations, reviews, evaluation, webhooks, documents, reports, flags.</summary>
[Collection(ApiCollection.Name)]
public sealed class PlatformApiTests(TestDatabase db) : IDisposable
{
    private const string Password = "Second-Person-1234";
    private static readonly string[] Features =
    [
        "temperature", "vibration_x", "vibration_y", "vibration_z", "pressure", "current", "rpm", "humidity",
        "vib_rms", "vib_peak", "vib_kurtosis", "bearing_temp", "oil_pressure", "flow_rate", "torque", "noise_db",
    ];

    private readonly ApiFactory _factory = new(db);

    public void Dispose() => _factory.Dispose();

    // ------------------------------------------------------------------ maker-checker

    [DatabaseFact]
    public async Task A_rollout_starts_only_after_another_person_approved_it()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        await SetAsync(admin, SystemConfigKeys.ApprovalDeploymentsRequired, "true");
        try
        {
            using var approver = await SignInNewAsync(admin, RoleNames.ReleaseApprover);
            var (campaign, groupId) = await PrepareRolloutAsync(admin);
            Assert.True(campaign.ApprovalRequired);

            var tooEarly = await admin.PostAsJsonAsync($"/api/deployments/{campaign.Id}/start", new { });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, tooEarly.StatusCode);
            Assert.Contains("approval_required", await tooEarly.Content.ReadAsStringAsync(), StringComparison.Ordinal);

            var request = await PostAsync<ApprovalDto>(admin, $"/api/approvals/deployments/{campaign.Id}", new SubmitApprovalRequest("tested in the lab"));
            Assert.Equal(ApprovalStatus.Pending, request.Status);
            Assert.Contains("1 device(s)", request.Summary, StringComparison.Ordinal);
            Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/approvals/deployments/{campaign.Id}", new { })).StatusCode);

            // The maker cannot be the checker, although an administrator has the permission.
            var own = await admin.PostAsJsonAsync($"/api/approvals/{request.Id}/approve", new { });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, own.StatusCode);
            Assert.Contains("four_eyes", await own.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            Assert.Equal(HttpStatusCode.Forbidden, (await approver.PostAsJsonAsync($"/api/deployments/{campaign.Id}/start", new { })).StatusCode); // and the checker cannot start
            Assert.Equal(HttpStatusCode.BadRequest, (await approver.PostAsJsonAsync($"/api/approvals/{request.Id}/reject", new { })).StatusCode); // a rejection needs a reason

            Assert.Equal(ApprovalStatus.Approved, (await PostAsync<ApprovalDto>(approver, $"/api/approvals/{request.Id}/approve", new ApprovalDecisionRequest("ok"))).Status);

            // Changing the approved rollout cancels the approval.
            var update = new UpdateCampaignRequest(campaign.Name, null, campaign.ModelVersionId, [groupId], 50, 60, 0.05m, 500, 10, true, 30, null);
            (await admin.PutAsJsonAsync($"/api/deployments/{campaign.Id}", update, ApiFactory.Json)).EnsureSuccessStatusCode();
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostAsJsonAsync($"/api/deployments/{campaign.Id}/start", new { })).StatusCode);

            var second = await PostAsync<ApprovalDto>(admin, $"/api/approvals/deployments/{campaign.Id}", new { });
            await PostAsync<ApprovalDto>(approver, $"/api/approvals/{second.Id}/approve", new { });
            var started = await PostAsync<CampaignDto>(admin, $"/api/deployments/{campaign.Id}/start", new { });
            Assert.NotNull(started.StartedAt);
            Assert.Equal(ApprovalStatus.Approved, started.Approval!.Status);

            var history = (await admin.GetFromJsonAsync<IReadOnlyList<HistoryEntryDto>>($"/api/deployments/{campaign.Id}/history", ApiFactory.Json))!;
            Assert.Equal(2, history.Count(h => h.EventType == DeploymentEvents.ApprovalGranted));
            Assert.Equal(1L, await db.ScalarAsync<long>($"select count(*) from audit_logs where action = 'approval.decide' and outcome = 'Denied' and entity_id = '{campaign.Id}'"));
        }
        finally
        {
            await SetAsync(admin, SystemConfigKeys.ApprovalDeploymentsRequired, "false");
        }
    }

    // ------------------------------------------------------------------ organisations

    [DatabaseFact]
    public async Task Users_of_an_organisation_see_only_their_own_fleet()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var west = await PostAsync<OrganisationDto>(admin, "/api/organisations", new CreateOrganisationRequest("west-" + Short(), "West plant"));
        var (campaign, groupId) = await PrepareRolloutAsync(admin);
        var (other, otherGroup) = await PrepareRolloutAsync(admin);
        west = await PostAsync<OrganisationDto>(admin, $"/api/organisations/{west.Id}/device-groups", new AssignGroupsRequest([groupId]));
        Assert.Equal((1, 1), (west.DeviceCount, west.GroupCount));

        using var user = await SignInNewAsync(admin, RoleNames.Administrator, west.Id);
        var devices = (await user.GetFromJsonAsync<PagedResult<DeviceSummaryDto>>("/api/devices", ApiFactory.Json))!;
        var device = Assert.Single(devices.Items);
        var groups = await user.GetStringAsync("/api/device-groups");
        Assert.Contains(groupId.ToString(), groups, StringComparison.Ordinal);
        Assert.DoesNotContain(otherGroup.ToString(), groups, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await user.GetAsync($"/api/deployments/{other.Id}")).StatusCode);
        Assert.Equal(1, (await user.GetFromJsonAsync<DashboardDto>("/api/telemetry/dashboard", ApiFactory.Json))!.Kpis.TotalDevices);
        Assert.True((await admin.GetFromJsonAsync<DashboardDto>("/api/telemetry/dashboard", ApiFactory.Json))!.Kpis.TotalDevices > 1); // the cached dashboard is not shared

        // Platform settings stay out of reach, even for an administrator of the organisation.
        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync("/api/system/configurations")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PostAsJsonAsync("/api/organisations", new CreateOrganisationRequest("x", "x"))).StatusCode);

        // New records belong to the organisation without being told.
        var rollout = await PostAsync<CampaignDto>(user, "/api/deployments", new CreateCampaignRequest("west-" + Short(), null, campaign.ModelVersionId, [groupId]));
        Assert.Equal(west.Id, await db.ScalarAsync<Guid>($"select organisation_id from deployment_campaigns where id = '{rollout.Id}'"));
        var colleague = await PostAsync<CreatedUserDto>(user, "/api/users", new CreateUserRequest("u" + Short(), $"{Short()}@test.local", "Colleague", [RoleNames.Viewer], Password, Guid.NewGuid()));
        Assert.Equal(west.Id, colleague.User.OrganisationId);
        Assert.Equal(2, (await user.GetFromJsonAsync<PagedResult<UserDto>>("/api/users", ApiFactory.Json))!.Items.Count);
        Assert.Equal(HttpStatusCode.NotFound, (await user.GetAsync($"/api/telemetry/devices/{await db.ScalarAsync<Guid>($"select device_id from device_group_mapping where group_id = '{otherGroup}'")}")).StatusCode);
        Assert.NotEqual(Guid.Empty, device.Id);

        // Suspended: no new sessions.
        (await admin.PutAsJsonAsync($"/api/organisations/{west.Id}", new UpdateOrganisationRequest("West plant", false), ApiFactory.Json)).EnsureSuccessStatusCode();
        using var anonymous = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/auth/login", new { username = colleague.User.Username, password = Password })).StatusCode);
    }

    // ------------------------------------------------------------------ human in the loop

    [DatabaseFact]
    public async Task Windows_with_many_anomalies_are_judged_by_a_person()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        using var device = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId);
        using var agent = DeviceEnroller.DeviceClient(_factory, device);
        var (_, version) = await UploadAsync(admin, SyntheticModels.Onnx(200), "1.0.0", null);
        var now = DateTimeOffset.UtcNow;
        InferenceWindow Window(int ago, int anomalies, double score, Guid? versionId = null) => new(Guid.CreateVersion7(), versionId ?? version.Id, now.AddSeconds(-ago), now.AddSeconds(-ago + 10), 100, 100, 0, anomalies, 5, 5, 8, 9, 1000, 50, null, null, [new AnomalySample(now, score)]);
        (await agent.PostAsJsonAsync("/api/telemetry/inference", new InferenceTelemetryBatch([Window(120, 2, 1.5), Window(90, 40, 3.5), Window(60, 60, 9)]), ApiFactory.Json)).EnsureSuccessStatusCode();

        Assert.True(await CollectAsync() >= 1);
        var open = (await admin.GetFromJsonAsync<PagedResult<AnomalyReviewDto>>($"/api/reviews?deviceId={device.DeviceId}", ApiFactory.Json))!;
        var review = Assert.Single(open.Items); // 2% is too few, and the last window falls into the pause after the second
        Assert.Equal((40, 3.5, ReviewStatus.Open), (review.AnomalyCount, review.MaxScore, review.Status));
        Assert.Equal(0, await CollectAsync());

        // A new version on the same device is judged by itself, without waiting for the pause.
        var (_, next) = await UploadAsync(admin, SyntheticModels.Onnx(201), "1.1.0", null);
        (await agent.PostAsJsonAsync("/api/telemetry/inference", new InferenceTelemetryBatch([Window(40, 50, 4, next.Id)]), ApiFactory.Json)).EnsureSuccessStatusCode();
        Assert.Equal(1, await CollectAsync());

        using var viewer = await SignInNewAsync(admin, RoleNames.Viewer);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PutAsJsonAsync($"/api/reviews/{review.Id}", new ReviewDecisionRequest(ReviewStatus.Confirmed, null), ApiFactory.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/reviews/{review.Id}", new ReviewDecisionRequest(ReviewStatus.Open, null), ApiFactory.Json)).StatusCode);
        (await admin.PutAsJsonAsync($"/api/reviews/{review.Id}", new ReviewDecisionRequest(ReviewStatus.FalseAlarm, "sensor was being serviced"), ApiFactory.Json)).EnsureSuccessStatusCode();
        var quality = (await admin.GetFromJsonAsync<IReadOnlyList<ReviewQualityDto>>("/api/reviews/quality", ApiFactory.Json))!;
        Assert.Equal(0, Assert.Single(quality, q => q.ModelVersionId == version.Id).Precision);

        async Task<int> CollectAsync()
        {
            using var scope = _factory.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<IAnomalyReviewService>().CollectAsync(CancellationToken.None);
        }
    }

    // ------------------------------------------------------------------ evaluation

    [DatabaseFact]
    public async Task Evaluation_tells_a_good_model_from_a_faulty_one_and_can_block_the_release()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var baseline = JsonSerializer.Serialize(SensorBaseline.Create(Features), JsonSerializerOptions.Web);
        var (modelId, good) = await UploadAsync(admin, new OnnxModelBuilder { Seed = 7 }.Build(), "1.0.0", baseline);
        var (_, faulty) = await UploadAsync(admin, new OnnxModelBuilder { Seed = 42, DecoderGain = 25f, DecoderBias = 3f }.Build(), "2.0.0", baseline, modelId);
        var (_, broken) = await UploadAsync(admin, SyntheticModels.Onnx(300), "3.0.0", baseline, modelId);

        var passed = await PostAsync<EvaluationDto>(admin, $"/api/models/{modelId}/versions/{good.Id}/evaluate", new { });
        Assert.True(passed.Passed, string.Join("; ", passed.Checks.Select(c => $"{c.Name}: {c.Measured} ({c.Limit})")));
        Assert.InRange(passed.Metrics.Auc!.Value, 0.95, 1);
        Assert.Equal(EvaluationService.BaselineDataset, passed.Dataset);

        var failed = await PostAsync<EvaluationDto>(admin, $"/api/models/{modelId}/versions/{faulty.Id}/evaluate", new { });
        Assert.False(failed.Passed);
        Assert.True(failed.Metrics.FalseAlarmRate > 0.9);
        Assert.Contains("ONNX Runtime", Assert.Single((await PostAsync<EvaluationDto>(admin, $"/api/models/{modelId}/versions/{broken.Id}/evaluate", new { })).Checks).Measured, StringComparison.Ordinal);
        Assert.Equal(3, (await admin.GetFromJsonAsync<IReadOnlyList<EvaluationDto>>($"/api/models/{modelId}/evaluations", ApiFactory.Json))!.Count);

        await SetAsync(admin, SystemConfigKeys.EvaluationRequiredForRelease, "true");
        try
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await ReleaseAsync(admin, modelId, faulty.Id)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await ReleaseAsync(admin, modelId, good.Id)).StatusCode);
        }
        finally
        {
            await SetAsync(admin, SystemConfigKeys.EvaluationRequiredForRelease, "false");
        }
    }

    // ------------------------------------------------------------------ connectors

    [DatabaseFact]
    public async Task Webhooks_are_signed_sent_once_and_retried_after_a_failure()
    {
        var sender = new RecordingSender();
        using var factory = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.Replace(ServiceDescriptor.Singleton<IWebhookSender>(sender))));
        using var admin = factory.CreateClient();
        DeviceEnroller.UseBearer(admin, (await ApiFactory.LoginAsync(admin)).AccessToken);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/connectors/webhooks", new SaveWebhookConnectorRequest("x", "http://plain.example", ["*"]))).StatusCode);
        var type = "test.event_" + Short();
        var connector = await PostAsync<WebhookConnectorDto>(admin, "/api/connectors/webhooks", new SaveWebhookConnectorRequest("mes-" + Short(), "https://mes.example/hook", [type]));
        var secret = (await admin.GetFromJsonAsync<WebhookSecretDto>($"/api/connectors/webhooks/{connector.Id}/secret", ApiFactory.Json))!;

        using (var scope = factory.Services.CreateScope())
        {
            var publisher = scope.ServiceProvider.GetRequiredService<INotificationPublisher>();
            await publisher.PublishAsync(new NotificationDraft(type, NotificationSeverity.Info, "First", "one"), CancellationToken.None);
            await publisher.PublishAsync(new NotificationDraft("other.event", NotificationSeverity.Info, "Other", "not subscribed"), CancellationToken.None);
        }

        sender.Answer = 503;
        await DeliverAsync();
        await DeliverAsync(); // not due yet
        Assert.Single(sender.Sent);
        await db.ScalarAsync<int>($"update webhook_deliveries set next_attempt_at = now() - interval '1 minute' where connector_id = '{connector.Id}' returning 1");
        sender.Answer = 200;
        await DeliverAsync();
        await DeliverAsync();
        Assert.Equal(2, sender.Sent.Count);

        var (payload, headers) = sender.Sent.Last();
        Assert.Contains("First", payload, StringComparison.Ordinal);
        var parts = headers[secret.Header].Split(',');
        var expected = HMACSHA256.HashData(Convert.FromHexString(secret.Secret), Encoding.UTF8.GetBytes($"{parts[0][2..]}.{payload}"));
        Assert.Equal("v1=" + Convert.ToHexStringLower(expected), parts[1]);
        var delivery = Assert.Single((await admin.GetFromJsonAsync<PagedResult<WebhookDeliveryDto>>($"/api/connectors/webhooks/{connector.Id}/deliveries", ApiFactory.Json))!.Items);
        Assert.Equal((DeliveryStatus.Delivered, 2, 200), (delivery.Status, delivery.Attempts, delivery.ResponseCode));
        (await admin.DeleteAsync($"/api/connectors/webhooks/{connector.Id}")).EnsureSuccessStatusCode();

        async Task DeliverAsync()
        {
            using var scope = factory.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IWebhookService>().DeliverDueAsync(CancellationToken.None);
        }
    }

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.20.0.5", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    [InlineData("93.184.216.34", true)]
    [InlineData("2606:2800:220:1::1", true)]
    public void Connectors_cannot_reach_the_internal_network(string address, bool allowed) => Assert.Equal(allowed, WebhookSender.IsPublic(IPAddress.Parse(address)));

    // ------------------------------------------------------------------ documents, reports, flags

    [DatabaseFact]
    public async Task Documents_are_checked_stored_and_protected_by_the_permission_of_their_record()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var (modelId, _) = await UploadAsync(admin, SyntheticModels.Onnx(400), "1.0.0", null);
        var pdf = "%PDF-1.7 model card"u8.ToArray();
        Assert.Equal(HttpStatusCode.BadRequest, (await AttachAsync(admin, modelId, "tool.exe", pdf)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AttachAsync(admin, modelId, "card.pdf", "MZ"u8.ToArray())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AttachAsync(admin, Guid.NewGuid(), "card.pdf", pdf)).StatusCode);
        var response = await AttachAsync(admin, modelId, "..\\..\\card.pdf", pdf);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var document = (await response.Content.ReadFromJsonAsync<DocumentDto>(ApiFactory.Json))!;
        Assert.Equal("card.pdf", document.FileName);

        using var viewer = await SignInNewAsync(admin, RoleNames.Viewer);
        var download = await viewer.GetAsync($"/api/documents/{document.Id}/content");
        Assert.Equal(pdf, await download.Content.ReadAsByteArrayAsync());
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.DeleteAsync($"/api/documents/{document.Id}")).StatusCode);
        (await admin.DeleteAsync($"/api/documents/{document.Id}")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"/api/documents/{document.Id}/content")).StatusCode);
    }

    [DatabaseFact]
    public async Task Reports_follow_permissions_and_flags_switch_modules_off()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        await PrepareRolloutAsync(admin);
        foreach (var report in (await admin.GetFromJsonAsync<IReadOnlyList<ReportInfoDto>>("/api/reports", ApiFactory.Json))!)
        {
            var file = await admin.GetAsync($"/api/reports/{report.Name}.csv");
            Assert.True(file.IsSuccessStatusCode, $"{report.Name}: {await file.Content.ReadAsStringAsync()}");
            Assert.Equal("text/csv", file.Content.Headers.ContentType!.MediaType);
            Assert.Contains(',', (await file.Content.ReadAsStringAsync()).Split("\r\n")[0]);
        }

        using var operatorClient = await SignInNewAsync(admin, RoleNames.FleetOperator);
        Assert.Equal(HttpStatusCode.Forbidden, (await operatorClient.GetAsync("/api/reports/audit.csv")).StatusCode);
        Assert.DoesNotContain(await operatorClient.GetFromJsonAsync<List<ReportInfoDto>>("/api/reports", ApiFactory.Json) ?? [], r => r.Name == "audit");
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/reports/unknown.csv")).StatusCode);
        Assert.Equal("INR", (await admin.GetFromJsonAsync<AiUsageDto>("/api/reports/ai-usage", ApiFactory.Json))!.Currency);

        await SetAsync(admin, SystemConfigKeys.FeatureReports, "false");
        try
        {
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/reports")).StatusCode);
            Assert.False((await operatorClient.GetFromJsonAsync<Dictionary<string, bool>>("/api/system/features"))!["reports"]);
        }
        finally
        {
            await SetAsync(admin, SystemConfigKeys.FeatureReports, "true");
        }

        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/system/jobs")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await operatorClient.GetAsync("/api/system/jobs")).StatusCode);
    }

    [Fact]
    public void Csv_cells_are_quoted_and_cannot_become_formulas() =>
        Assert.Equal("plain,\"a \"\"b\"\", c\",,'=1+1,-5.2,'-cmd\r\n", Csv.Line(["plain", "a \"b\", c", null, "=1+1", "-5.2", "-cmd"]));

    [Fact]
    public void Auc_is_one_for_perfect_and_half_for_random_separation()
    {
        Assert.Equal(1, EvaluationData.Auc([1, 2, 3], [4, 5]));
        Assert.Equal(0, EvaluationData.Auc([4, 5], [1, 2, 3]));
        Assert.Equal(0.5, EvaluationData.Auc([1, 1], [1, 1]));
    }

    [Fact]
    public async Task Job_monitor_keeps_the_last_result_and_counts_failures()
    {
        var jobs = new JobMonitor(TimeProvider.System);
        jobs.Register("job", "does something", TimeSpan.FromSeconds(5));
        await jobs.RunAsync("job", () => Task.FromResult<string?>("3 done"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => jobs.RunAsync("job", () => throw new InvalidOperationException("secret detail")));
        var job = Assert.Single(jobs.List());
        Assert.Equal((2L, 1L, "InvalidOperationException", "3 done"), (job.Runs, job.Failures, job.LastError, job.LastResult));
    }

    // ------------------------------------------------------------------ helpers

    private static string Short() => Guid.NewGuid().ToString("N")[..10];

    private static async Task<T> PostAsync<T>(HttpClient client, string path, object body)
    {
        var response = await client.PostAsJsonAsync(path, body, ApiFactory.Json);
        Assert.True(response.IsSuccessStatusCode, $"{path}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>(ApiFactory.Json))!;
    }

    private static async Task SetAsync(HttpClient admin, string key, string value) =>
        (await admin.PutAsJsonAsync($"/api/system/configurations/{key}", new UpdateConfigurationRequest(value))).EnsureSuccessStatusCode();

    private async Task<HttpClient> SignInNewAsync(HttpClient admin, string role, Guid? organisationId = null)
    {
        var name = "u" + Short();
        await PostAsync<CreatedUserDto>(admin, "/api/users", new CreateUserRequest(name, $"{name}@test.local", "Test " + role, [role], Password, organisationId));
        return await _factory.CreateAuthenticatedClientAsync(name, Password);
    }

    private static async Task<(Guid ModelId, ModelVersionDto Version)> UploadAsync(HttpClient admin, byte[] model, string number, string? baseline, Guid? modelId = null)
    {
        modelId ??= (await PostAsync<ModelDto>(admin, "/api/models", new CreateModelRequest("m-" + Short(), null, "anomaly-detection"))).Id;
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(model);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(content, "file", "model.onnx");
        form.Add(new StringContent(number), "version");
        form.Add(new StringContent("[{\"name\":\"input\",\"dtype\":\"float32\",\"shape\":[-1,16]}]"), "inputSpec");
        form.Add(new StringContent("[{\"name\":\"reconstruction_error\",\"dtype\":\"float32\",\"shape\":[-1,1]}]"), "outputSpec");
        if (baseline is not null) form.Add(new StringContent(baseline), "baselineStats");
        form.Add(new StringContent(SyntheticModels.GatewayX64ClassId.ToString()), "targetDeviceClassIds");
        var upload = await admin.PostAsync($"/api/models/{modelId}/versions", form);
        Assert.True(upload.StatusCode == HttpStatusCode.Created, await upload.Content.ReadAsStringAsync());
        return (modelId.Value, (await upload.Content.ReadFromJsonAsync<ModelVersionDto>(ApiFactory.Json))!);
    }

    private static async Task<HttpResponseMessage> ReleaseAsync(HttpClient admin, Guid modelId, Guid versionId)
    {
        await PostAsync<JsonElement>(admin, $"/api/models/{modelId}/versions/{versionId}/package", new { });
        await PostAsync<JsonElement>(admin, $"/api/models/{modelId}/sign", new VersionIdRequest(versionId));
        await PostAsync<JsonElement>(admin, $"/api/models/{modelId}/verify", new VersionIdRequest(versionId));
        return await admin.PostAsync($"/api/models/{modelId}/versions/{versionId}/release", null);
    }

    /// <summary>One device in a group of its own and a drafted rollout of a released version to it.</summary>
    private async Task<(CampaignDto Campaign, Guid GroupId)> PrepareRolloutAsync(HttpClient admin)
    {
        var group = await PostAsync<DeviceGroupDto>(admin, "/api/device-groups", new CreateDeviceGroupRequest("g-" + Short(), null));
        using var device = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId, groupId: group.Id);
        var (modelId, version) = await UploadAsync(admin, SyntheticModels.Onnx(Random.Shared.Next(64, 60_000)), "1.0.0", null);
        (await ReleaseAsync(admin, modelId, version.Id)).EnsureSuccessStatusCode();
        return (await PostAsync<CampaignDto>(admin, "/api/deployments", new CreateCampaignRequest("c-" + Short(), null, version.Id, [group.Id], MinInferenceSamples: 10)), group.Id);
    }

    private static async Task<HttpResponseMessage> AttachAsync(HttpClient client, Guid modelId, string fileName, byte[] bytes)
    {
        using var form = new MultipartFormDataContent { { new StringContent("Model"), "entityType" }, { new StringContent(modelId.ToString()), "entityId" }, { new ByteArrayContent(bytes), "file", fileName } };
        return await client.PostAsync("/api/documents", form);
    }

    private sealed class RecordingSender : IWebhookSender
    {
        public ConcurrentQueue<(string Payload, IReadOnlyDictionary<string, string> Headers)> Sent { get; } = [];
        public int Answer { get; set; } = 200;

        public Task<int> SendAsync(Uri url, string payload, IReadOnlyDictionary<string, string> headers, CancellationToken ct)
        {
            Sent.Enqueue((payload, headers));
            return Task.FromResult(Answer);
        }
    }
}
