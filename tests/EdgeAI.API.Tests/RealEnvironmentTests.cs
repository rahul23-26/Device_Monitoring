using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using EdgeAI.Application.Common;
using EdgeAI.Application.Devices;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Application.Telemetry;
using EdgeAI.Domain.Enums;
using EdgeAI.EdgeAgent;
using EdgeAI.EdgeAgent.Commands;
using EdgeAI.EdgeAgent.Configuration;
using EdgeAI.EdgeAgent.Identity;
using EdgeAI.EdgeAgent.Platform;
using EdgeAI.EdgeAgent.Simulation;
using EdgeAI.EdgeAgent.Telemetry;
using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Constants;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Formatter;
using MQTTnet.Protocol;
using MQTTnet.Server;

namespace EdgeAI.API.Tests;

/// <summary>
/// Real operation: the agent's own broker session, buffer and uploader against the API and the database, what the
/// platform says about its connections, and the separation of measured from generated data.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class RealEnvironmentTests(TestDatabase db)
{
    [DatabaseFact]
    public async Task Agent_reports_over_the_broker_and_deletes_only_what_the_platform_confirmed()
    {
        var port = FreePort();
        using var broker = await StartBrokerAsync(port);
        using var factory = new ApiFactory(db, mqttPort: port);
        using var admin = await factory.CreateAuthenticatedClientAsync();
        using var device = await DeviceEnroller.EnrolAsync(factory, admin, SyntheticModels.GatewayX64ClassId);
        var (_, version) = await TelemetryApiTests.UploadVersionAsync(admin);
        using var agent = new Agent(factory, device, port);
        await UntilAsync(async () => (await EnvironmentAsync(admin)).Broker is { Enabled: true, Connected: true, Since: not null }, "the platform listening on the broker");
        await UntilAsync(async () => agent.Connection.IsConnected && (await DeviceAsync(admin, device.DeviceId)).Status == DeviceStatus.Online, "the device's presence");

        // The heartbeat says where the data comes from; nothing is assumed before it.
        var before = await DeviceAsync(admin, device.DeviceId);
        Assert.Equal((DeviceDataSource.Unknown, null), (before.DataSource, before.LastHeartbeatAt));
        Assert.True(await agent.Connection.TryPublishHeartbeatAsync(new Heartbeat(AgentState.AgentVersion, 12, null, 5, DateTimeOffset.UtcNow, SensorSources.System, false), CancellationToken.None));
        await UntilAsync(async () => (await DeviceAsync(admin, device.DeviceId)) is { DataSource: DeviceDataSource.System, LastHeartbeatAt: not null, TestFaults: false }, "the heartbeat");

        var now = DateTimeOffset.UtcNow;
        var windows = Enumerable.Range(0, 3).Select(i => TelemetryApiTests.Window(version.Id, now.AddSeconds(-60 + (10 * i)), success: 50) with { DataSource = SensorSources.System }).ToList();
        var samples = Enumerable.Range(0, 2).Select(i => TelemetryApiTests.Sample(now.AddSeconds(-30 + (10 * i)), cpu: 20 + (10 * i))).ToList();
        windows.ForEach(w => agent.Buffer.Enqueue(BufferKind.InferenceWindow, w.BatchId, JsonSerializer.SerializeToUtf8Bytes(w, AgentJsonContext.Default.InferenceWindow)));
        samples.ForEach(s => agent.Buffer.Enqueue(BufferKind.DeviceSample, s.SampleId, JsonSerializer.SerializeToUtf8Bytes(s, AgentJsonContext.Default.DeviceSample)));

        Assert.True(await agent.Uploader.DrainOnceAsync(CancellationToken.None));
        Assert.Equal(0, agent.Buffer.Count());
        Assert.Equal(0, agent.Https.Calls); // confirmed on the broker, so HTTPS was not needed
        Assert.Equal(3L, await db.ScalarAsync<long>($"select count(*) from inference_telemetry where device_id = '{device.DeviceId}' and data_source = 'System'"));
        Assert.Equal(2L, await db.ScalarAsync<long>($"select count(*) from device_telemetry where device_id = '{device.DeviceId}'"));

        // The fleet list shows the newest sample of the device and where its data comes from.
        var row = Assert.Single((await admin.GetFromJsonAsync<PagedResult<DeviceSummaryDto>>($"/api/devices?search={device.DeviceCode}", ApiFactory.Json))!.Items);
        Assert.Equal((DeviceDataSource.System, 30d, 50d, 25d), (row.DataSource, row.Usage!.CpuPercent, row.Usage.MemoryPercent, row.Usage.DiskPercent));
        Assert.Equal(samples[1].CollectedAt.ToUnixTimeMilliseconds(), row.Usage.CollectedAt.ToUnixTimeMilliseconds());
        Assert.NotNull(row.LastHeartbeatAt);
        Assert.Single((await admin.GetFromJsonAsync<PagedResult<DeviceSummaryDto>>($"/api/devices?search={device.DeviceCode}&dataSource=System", ApiFactory.Json))!.Items);
        Assert.Empty((await admin.GetFromJsonAsync<PagedResult<DeviceSummaryDto>>($"/api/devices?search={device.DeviceCode}&dataSource=Simulated", ApiFactory.Json))!.Items);
    }

    [DatabaseFact]
    public async Task Agent_uses_https_when_nobody_confirms_on_the_broker_and_nothing_is_lost_or_doubled()
    {
        var port = FreePort();
        using var broker = await StartBrokerAsync(port);
        using var factory = new ApiFactory(db); // the platform does not listen on this broker
        using var admin = await factory.CreateAuthenticatedClientAsync();
        using var device = await DeviceEnroller.EnrolAsync(factory, admin, SyntheticModels.GatewayX64ClassId);
        using var agent = new Agent(factory, device, port, answerTimeoutSeconds: 1);
        await UntilAsync(() => Task.FromResult(agent.Connection.IsConnected), "the broker session");
        Assert.Equal(new BrokerStateDto(false, false, null), (await EnvironmentAsync(admin)).Broker);

        var now = DateTimeOffset.UtcNow;
        var samples = Enumerable.Range(0, 3).Select(i => TelemetryApiTests.Sample(now.AddSeconds(-30 + (10 * i)), cpu: 40)).ToList();
        samples.ForEach(s => agent.Buffer.Enqueue(BufferKind.DeviceSample, s.SampleId, JsonSerializer.SerializeToUtf8Bytes(s, AgentJsonContext.Default.DeviceSample)));

        var watch = Stopwatch.StartNew();
        Assert.True(await agent.Uploader.DrainOnceAsync(CancellationToken.None));
        Assert.Equal((0, 1), (agent.Buffer.Count(), agent.Https.Calls));
        Assert.Equal(3L, await db.ScalarAsync<long>($"select count(*) from device_telemetry where device_id = '{device.DeviceId}'"));
        Assert.InRange(watch.Elapsed.TotalSeconds, 0.9, 15);

        // After one missing answer the broker is not asked again for a while: the next page goes out without waiting.
        var later = TelemetryApiTests.Sample(now, cpu: 41);
        agent.Buffer.Enqueue(BufferKind.DeviceSample, later.SampleId, JsonSerializer.SerializeToUtf8Bytes(later, AgentJsonContext.Default.DeviceSample));
        watch.Restart();
        Assert.True(await agent.Uploader.DrainOnceAsync(CancellationToken.None));
        Assert.True(watch.Elapsed < TimeSpan.FromMilliseconds(900), $"took {watch.Elapsed}");
        Assert.Equal(4L, await db.ScalarAsync<long>($"select count(*) from device_telemetry where device_id = '{device.DeviceId}'"));
    }

    [DatabaseFact]
    public async Task Broker_uploads_are_answered_once_stored_and_broken_or_revoked_senders_are_refused()
    {
        var port = FreePort();
        using var broker = await StartBrokerAsync(port);
        using var factory = new ApiFactory(db, mqttPort: port);
        using var admin = await factory.CreateAuthenticatedClientAsync();
        using var device = await DeviceEnroller.EnrolAsync(factory, admin, SyntheticModels.GatewayX64ClassId);
        using var revoked = await DeviceEnroller.EnrolAsync(factory, admin, SyntheticModels.GatewayX64ClassId);
        var (_, version) = await TelemetryApiTests.UploadVersionAsync(admin);
        await UntilAsync(async () => (await EnvironmentAsync(admin)).Broker.Connected, "the platform listening on the broker");

        var answers = new ConcurrentDictionary<Guid, TelemetrySync>();
        using var session = new MqttClientFactory().CreateMqttClient();
        session.ApplicationMessageReceivedAsync += e =>
        {
            var answer = JsonSerializer.Deserialize(e.ApplicationMessage.Payload.ToArray(), AgentJsonContext.Default.TelemetrySync)!;
            answers[answer.MessageId] = answer;
            return Task.CompletedTask;
        };
        await session.ConnectAsync(new MqttClientOptionsBuilder().WithTcpServer("127.0.0.1", port).WithClientId("raw-" + device.DeviceCode).WithProtocolVersion(MqttProtocolVersion.V500).Build());
        await session.SubscribeAsync(EdgeTopics.Sync(device.DeviceCode), MqttQualityOfServiceLevel.AtLeastOnce);
        Task Publish<T>(string topic, T message, JsonTypeInfo<T> type) => session.PublishAsync(new MqttApplicationMessageBuilder().WithTopic(topic)
            .WithPayload(JsonSerializer.SerializeToUtf8Bytes(message, type)).WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).Build());
        async Task<TelemetrySync> AnswerAsync(Guid id)
        {
            await UntilAsync(() => Task.FromResult(answers.ContainsKey(id)), "the answer to " + id);
            return answers[id];
        }

        // Stored, then confirmed. The same items under a new message id (a lost answer) are recognised.
        var sample = TelemetryApiTests.Sample(DateTimeOffset.UtcNow, cpu: 55);
        var (first, second) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await Publish(EdgeTopics.Telemetry(device.DeviceCode), new DeviceTelemetryBatch([sample], first), AgentJsonContext.Default.DeviceTelemetryBatch);
        var stored = await AnswerAsync(first);
        Assert.Equal((1, 0, null), (stored.Ack!.Stored, stored.Ack.Duplicates, stored.Error));
        await Publish(EdgeTopics.Telemetry(device.DeviceCode), new DeviceTelemetryBatch([sample], second), AgentJsonContext.Default.DeviceTelemetryBatch);
        var repeated = await AnswerAsync(second);
        Assert.Equal((0, 1), (repeated.Ack!.Stored, repeated.Ack.Duplicates));
        Assert.Equal(1L, await db.ScalarAsync<long>($"select count(*) from device_telemetry where device_id = '{device.DeviceId}'"));

        // One good and one inconsistent window: the answer names both, as over HTTPS.
        var good = TelemetryApiTests.Window(version.Id, DateTimeOffset.UtcNow.AddSeconds(-20), success: 10) with { DataSource = SensorSources.Mqtt };
        var bad = TelemetryApiTests.Window(version.Id, DateTimeOffset.UtcNow.AddSeconds(-20), success: 10) with { InferenceCount = 11 };
        var third = Guid.CreateVersion7();
        await Publish(EdgeTopics.Inference(device.DeviceCode), new InferenceTelemetryBatch([good, bad], third), AgentJsonContext.Default.InferenceTelemetryBatch);
        var mixed = await AnswerAsync(third);
        Assert.Equal((good.BatchId, bad.BatchId), (Assert.Single(mixed.Ack!.AcceptedIds), Assert.Single(mixed.Ack.RejectedIds!)));
        Assert.Equal("Mqtt", await db.ScalarAsync<string>($"select data_source from inference_telemetry where batch_id = '{good.BatchId}'"));

        // An empty upload is answered as invalid; no message id, nonsense and unknown devices get no answer and stop nothing.
        var empty = Guid.CreateVersion7();
        await Publish(EdgeTopics.Inference(device.DeviceCode), new InferenceTelemetryBatch([], empty), AgentJsonContext.Default.InferenceTelemetryBatch);
        var invalid = await AnswerAsync(empty);
        Assert.Equal((null, "invalid"), (invalid.Ack, invalid.Error));
        await Publish(EdgeTopics.Telemetry(device.DeviceCode), new DeviceTelemetryBatch([TelemetryApiTests.Sample(DateTimeOffset.UtcNow, cpu: 1)]), AgentJsonContext.Default.DeviceTelemetryBatch);
        await session.PublishAsync(new MqttApplicationMessageBuilder().WithTopic(EdgeTopics.Telemetry(device.DeviceCode)).WithPayload("{ not json").Build());
        await Publish(EdgeTopics.Heartbeat("no-such-device"), Beat("9.9.9"), AgentJsonContext.Default.Heartbeat);

        // A revoked certificate still opens a session until it expires, but the platform no longer listens to its owner.
        (await admin.PostAsJsonAsync($"/api/devices/{revoked.DeviceId}/certificates/revoke", new RevokeCertificateRequest("lost device"), ApiFactory.Json)).EnsureSuccessStatusCode();
        await Publish(EdgeTopics.Heartbeat(revoked.DeviceCode), Beat("6.6.6"), AgentJsonContext.Default.Heartbeat);
        await Publish(EdgeTopics.Heartbeat(device.DeviceCode), Beat("1.2.3"), AgentJsonContext.Default.Heartbeat);
        await UntilAsync(async () => (await DeviceAsync(admin, device.DeviceId)).AgentVersion == "1.2.3", "the heartbeat after the refused messages");
        var refused = await DeviceAsync(admin, revoked.DeviceId);
        Assert.NotEqual("6.6.6", refused.AgentVersion);
        Assert.Null(refused.LastHeartbeatAt);
        Assert.Equal(1L, await db.ScalarAsync<long>($"select count(*) from device_telemetry where device_id = '{device.DeviceId}'"));
    }

    [DatabaseFact]
    public async Task Environment_is_measured_from_the_database_the_broker_and_the_heartbeats()
    {
        using var factory = new ApiFactory(db);
        using var admin = await factory.CreateAuthenticatedClientAsync();
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/system/environment")).StatusCode);

        // Devices of other tests would decide the mode; they are taken offline first.
        await db.ScalarAsync<int>("update devices set status = 'Offline', last_seen_at = null; select 1");
        var empty = await EnvironmentAsync(admin);
        Assert.Equal((EnvironmentMode.NoDevices, (bool?)true, 0), (empty.Mode, empty.SimulationAllowed, empty.Devices!.Online));
        Assert.True(empty.Database is { Connected: true, LatencyMs: >= 0 } && empty.Database.Server!.StartsWith("PostgreSQL 1", StringComparison.Ordinal), empty.Database.ToString());
        Assert.Equal(await db.ScalarAsync<string>("select current_database()"), empty.Database.Name);

        using var real = await DeviceEnroller.EnrolAsync(factory, admin, SyntheticModels.GatewayX64ClassId);
        using var generated = await DeviceEnroller.EnrolAsync(factory, admin, SyntheticModels.GatewayX64ClassId);
        using var realAgent = DeviceEnroller.DeviceClient(factory, real);
        using var generatedAgent = DeviceEnroller.DeviceClient(factory, generated);

        // An agent that does not say where its data comes from (an older version) is not counted as real.
        await HeartbeatAsync(realAgent, source: null);
        var unknown = await EnvironmentAsync(admin);
        Assert.Equal((EnvironmentMode.Unknown, 1, 1), (unknown.Mode, unknown.Devices!.Online, unknown.Devices.UnknownOnline));
        await HeartbeatAsync(realAgent, SensorSources.System);
        var one = await EnvironmentAsync(admin);
        Assert.Equal((EnvironmentMode.Real, 1, 1, 0), (one.Mode, one.Devices!.Online, one.Devices.RealOnline, one.Devices.SimulatedOnline));
        Assert.NotNull(one.Devices.LastHeartbeatAt);

        await HeartbeatAsync(generatedAgent, SensorSources.Simulated);
        var mixed = await EnvironmentAsync(admin);
        Assert.Equal((EnvironmentMode.Mixed, 1, 1), (mixed.Mode, mixed.Devices!.RealOnline, mixed.Devices.SimulatedOnline));

        // A real source with a fault switch on no longer delivers what was measured.
        await HeartbeatAsync(realAgent, SensorSources.System, testFaults: true);
        var simulation = await EnvironmentAsync(admin);
        Assert.Equal((EnvironmentMode.Simulation, 0, 2), (simulation.Mode, simulation.Devices!.RealOnline, simulation.Devices.SimulatedOnline));
        var detail = await DeviceAsync(admin, real.DeviceId);
        Assert.Equal((DeviceDataSource.System, true), (detail.DataSource, detail.TestFaults));
    }

    [DatabaseFact]
    public async Task Database_outage_is_reported_as_such_and_never_answered_with_made_up_data()
    {
        var own = await db.CreateEmptyDatabaseAsync();
        using var factory = new ApiFactory(db, connectionString: own);
        using var admin = await factory.CreateAuthenticatedClientAsync();
        Assert.True((await EnvironmentAsync(admin)).Database.Connected);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/devices")).StatusCode);

        // The database goes away under the running platform.
        var name = new Npgsql.NpgsqlConnectionStringBuilder(own).Database!;
        await db.ScalarAsync<int>($"alter database \"{name}\" with allow_connections false; select count(pg_terminate_backend(pid))::int from pg_stat_activity where datname = '{name}'");
        try
        {
            var down = await EnvironmentAsync(admin);
            Assert.Equal((EnvironmentMode.Unknown, false, null, null), (down.Mode, down.Database.Connected, down.Database.Name, down.Devices));
            Assert.Null(down.SimulationAllowed);

            foreach (var path in new[] { "/api/devices", "/api/telemetry/dashboard", "/api/models", "/api/deployments" })
            {
                var response = await admin.GetAsync(path);
                var body = await response.Content.ReadAsStringAsync();
                Assert.True(response.StatusCode == HttpStatusCode.ServiceUnavailable, $"{path}: {(int)response.StatusCode} {body}");
                Assert.Contains("\"code\":\"database_unavailable\"", body, StringComparison.Ordinal);
                Assert.DoesNotContain(name, body, StringComparison.Ordinal); // no connection details to the browser
            }
        }
        finally
        {
            await db.ScalarAsync<int>($"alter database \"{name}\" with allow_connections true; select 1");
        }

        await UntilAsync(async () => (await EnvironmentAsync(admin)).Database.Connected, "the database coming back");
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/devices")).StatusCode);
    }

    [DatabaseFact]
    public async Task Dashboard_can_be_limited_to_measured_data()
    {
        using var factory = new ApiFactory(db);
        using var admin = await factory.CreateAuthenticatedClientAsync();
        using var real = await DeviceEnroller.EnrolAsync(factory, admin, SyntheticModels.GatewayX64ClassId);
        using var generated = await DeviceEnroller.EnrolAsync(factory, admin, SyntheticModels.GatewayX64ClassId);
        using var realAgent = DeviceEnroller.DeviceClient(factory, real);
        using var generatedAgent = DeviceEnroller.DeviceClient(factory, generated);
        var (_, version) = await TelemetryApiTests.UploadVersionAsync(admin);
        var now = DateTimeOffset.UtcNow;
        await HeartbeatAsync(realAgent, SensorSources.System);
        await HeartbeatAsync(generatedAgent, SensorSources.Simulated);
        await UploadAsync(realAgent, TelemetryApiTests.Window(version.Id, now.AddSeconds(-40), success: 70) with { DataSource = SensorSources.System });
        await UploadAsync(generatedAgent, TelemetryApiTests.Window(version.Id, now.AddSeconds(-40), success: 500) with { DataSource = SensorSources.Simulated });
        await UploadAsync(generatedAgent, TelemetryApiTests.Window(version.Id, now.AddSeconds(-20), success: 30)); // an older agent: no label

        async Task<long> CountAsync(string where) =>
            await db.ScalarAsync<long>($"select coalesce(sum(inference_count), 0)::bigint from inference_telemetry where window_start > now() - interval '24 hours' and {where}");
        var all = (await admin.GetFromJsonAsync<DashboardDto>("/api/telemetry/dashboard?range=24h", ApiFactory.Json))!;
        Assert.False(all.RealOnly);
        Assert.Equal(new InferenceSourcesDto(await CountAsync("data_source in ('System','Mqtt')"), await CountAsync("data_source = 'Simulated'"), await CountAsync("data_source = 'Unknown'")), all.Sources);
        Assert.Equal(all.Sources.Real + all.Sources.Simulated + all.Sources.Unlabelled, all.Kpis.TotalInferenceRequests);
        Assert.True(all.Sources is { Real: >= 70, Simulated: >= 500, Unlabelled: >= 30 });

        var measured = (await admin.GetFromJsonAsync<DashboardDto>("/api/telemetry/dashboard?range=24h&source=real", ApiFactory.Json))!;
        Assert.True(measured.RealOnly);
        Assert.Equal(all.Sources, measured.Sources); // what was left out stays visible
        Assert.Equal(all.Sources.Real, measured.Kpis.TotalInferenceRequests);
        Assert.Equal(await db.ScalarAsync<long>("select count(*) from devices where data_source in ('System','Mqtt') and not test_faults"), measured.Kpis.TotalDevices);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/telemetry/dashboard?source=fake")).StatusCode);
    }

    [DatabaseFact]
    public async Task Real_operating_mode_refuses_generated_settings_and_generated_data()
    {
        using var factory = new ApiFactory(db);
        using var admin = await factory.CreateAuthenticatedClientAsync();
        using var device = await DeviceEnroller.EnrolAsync(factory, admin, SyntheticModels.GatewayX64ClassId);
        using var agent = DeviceEnroller.DeviceClient(factory, device);
        var (_, version) = await TelemetryApiTests.UploadVersionAsync(admin);
        var simulated = AgentConfiguration.Default with { SensorSource = SensorSources.Simulated };
        var switched = AgentConfiguration.Default with { Simulation = new SimulationSwitches(false, false, 0.2, 0, 0) };

        // A new device reads real metrics unless someone decides otherwise.
        Assert.Equal(SensorSources.System, (await agent.GetFromJsonAsync<AgentMeResponse>("/api/agent/me", ApiFactory.Json))!.Configuration.SensorSource);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/devices/{device.DeviceId}/configuration", simulated, ApiFactory.Json)).StatusCode);

        await SetAsync(admin, "false");
        try
        {
            Assert.False((await EnvironmentAsync(admin)).SimulationAllowed);
            foreach (var configuration in new[] { simulated, switched })
            {
                var refused = await admin.PutAsJsonAsync($"/api/devices/{device.DeviceId}/configuration", configuration, ApiFactory.Json);
                Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
                Assert.Contains("\"code\":\"simulation_not_allowed\"", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }

            Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/devices/{device.DeviceId}/configuration", AgentConfiguration.Default, ApiFactory.Json)).StatusCode);

            var now = DateTimeOffset.UtcNow;
            var measured = TelemetryApiTests.Window(version.Id, now.AddSeconds(-40), success: 10) with { DataSource = SensorSources.System };
            var generated = TelemetryApiTests.Window(version.Id, now.AddSeconds(-20), success: 10) with { DataSource = SensorSources.Simulated };
            var ack = await UploadAsync(agent, measured, generated);
            Assert.Equal((measured.BatchId, generated.BatchId), (Assert.Single(ack.AcceptedIds), Assert.Single(ack.RejectedIds!)));
            Assert.Equal(0L, await db.ScalarAsync<long>($"select count(*) from inference_telemetry where batch_id = '{generated.BatchId}'"));
        }
        finally
        {
            await SetAsync(admin, "true");
        }

        static async Task SetAsync(HttpClient admin, string value) =>
            (await admin.PutAsJsonAsync($"/api/system/configurations/{SystemConfigKeys.SimulationAllowed}", new UpdateConfigurationRequest(value), ApiFactory.Json)).EnsureSuccessStatusCode();
    }

    private static Heartbeat Beat(string agentVersion) => new(agentVersion, 1, null, 0, DateTimeOffset.UtcNow, SensorSources.System);

    private static async Task HeartbeatAsync(HttpClient agent, string? source, bool testFaults = false) =>
        (await agent.PostAsJsonAsync("/api/agent/heartbeat", new Heartbeat("0.1.0-test", 5, null, 0, DateTimeOffset.UtcNow, source, testFaults), ApiFactory.Json)).EnsureSuccessStatusCode();

    private static async Task<TelemetryAck> UploadAsync(HttpClient agent, params InferenceWindow[] windows)
    {
        var response = await agent.PostAsJsonAsync("/api/telemetry/inference", new InferenceTelemetryBatch(windows), ApiFactory.Json);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<TelemetryAck>(ApiFactory.Json))!;
    }

    private static async Task<EnvironmentDto> EnvironmentAsync(HttpClient admin) => (await admin.GetFromJsonAsync<EnvironmentDto>("/api/system/environment", ApiFactory.Json))!;

    private static async Task<DeviceDetailDto> DeviceAsync(HttpClient admin, Guid id) => (await admin.GetFromJsonAsync<DeviceDetailDto>($"/api/devices/{id}", ApiFactory.Json))!;

    private static async Task<MqttServer> StartBrokerAsync(int port)
    {
        var broker = new MqttServerFactory().CreateMqttServer(new MqttServerOptionsBuilder().WithDefaultEndpoint().WithDefaultEndpointPort(port).WithDefaultEndpointBoundIPAddress(IPAddress.Loopback).Build());
        await broker.StartAsync();
        return broker;
    }

    private static async Task UntilAsync(Func<Task<bool>> condition, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!await condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), "Timed out waiting for " + what);
            await Task.Delay(100);
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>The agent's own classes, wired as in the agent: broker session, durable buffer, uploader, HTTPS client.</summary>
    private sealed class Agent : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly FaultInjection _faults = new();
        private readonly PlatformApiClient _api;
        private readonly Task _session;

        public Agent(ApiFactory factory, EnrolledDevice device, int brokerPort, int answerTimeoutSeconds = 10)
        {
            var root = Path.Combine(factory.ScratchRoot, "agent-" + device.DeviceCode);
            var options = Options.Create(new AgentOptions
            {
                ApiBaseUrl = "http://localhost", DeviceCode = device.DeviceCode, DeviceClassCode = "GATEWAY_X64", DataDirectory = root,
                MqttHost = "127.0.0.1", MqttPort = brokerPort, MqttTls = false, MqttAnswerTimeoutSeconds = answerTimeoutSeconds,
            });
            var state = new AgentState { DeviceId = device.DeviceId };
            var certificates = new CertificateStore(options, NullLogger<CertificateStore>.Instance);
            Https = new CountingHandler(factory.Server.CreateHandler(), device.CertificateHeader);
            _api = new PlatformApiClient(options, certificates, NullLogger<PlatformApiClient>.Instance, Https);
            Connection = new MqttConnection(options, certificates, state, _faults, NullLogger<MqttConnection>.Instance);
            Buffer = new SqliteBuffer(Path.Combine(root, "buffer.db"), 16);
            Uploader = new TelemetryUploader(_api, Connection, Buffer, _faults, state, NullLogger<TelemetryUploader>.Instance);
            _session = Connection.RunAsync((_, _) => Task.CompletedTask, _stop.Token);
        }

        public CountingHandler Https { get; }

        public MqttConnection Connection { get; }

        public SqliteBuffer Buffer { get; }

        public TelemetryUploader Uploader { get; }

        public void Dispose()
        {
            _stop.Cancel();
            try
            {
                _session.Wait(TimeSpan.FromSeconds(10));
            }
            catch (AggregateException)
            {
                // cancelled
            }

            Connection.Dispose();
            Buffer.Dispose();
            _api.Dispose();
            _faults.Dispose();
            _stop.Dispose();
        }
    }

    /// <summary>Sends the agent's HTTPS calls to the test server with the device certificate, as the gateway forwards it, and counts them.</summary>
    private sealed class CountingHandler(HttpMessageHandler inner, string certificateHeader) : DelegatingHandler(inner)
    {
        private int _calls;

        public int Calls => _calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            request.Headers.Add(ApiFactory.ClientCertificateHeader, certificateHeader);
            return base.SendAsync(request, cancellationToken);
        }
    }
}
