using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using EdgeAI.API.Workers;
using EdgeAI.Application.Common;
using EdgeAI.Application.Models;
using EdgeAI.Application.Registry;
using EdgeAI.Shared.Training;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.DependencyInjection;

namespace EdgeAI.API.Tests;

/// <summary>A device that answers HTTP with JSON on a real socket of this machine. It exists for these tests only.</summary>
internal sealed class JsonTestDevice : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    public JsonTestDevice(string body)
    {
        Body = body;
        _listener.Start();
        _loop = Task.Run(ServeAsync);
    }

    public string Body { get; set; }
    public int Requests { get; private set; }
    public string Url => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/status";

    private async Task ServeAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                await using var stream = client.GetStream();
                var buffer = new byte[4096];
                var text = new StringBuilder();
                while (!text.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                {
                    var read = await stream.ReadAsync(buffer, _stop.Token);
                    if (read == 0)
                    {
                        break;
                    }

                    text.Append(Encoding.ASCII.GetString(buffer, 0, read));
                }

                Requests++;
                var payload = Encoding.UTF8.GetBytes(Body);
                var head = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(head, _stop.Token);
                await stream.WriteAsync(payload, _stop.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
            {
                // the next request, or the end of the test
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        await _loop;
        _stop.Dispose();
    }
}

[Collection(ApiCollection.Name)]
public sealed class UniversalRegistryApiTests(TestDatabase db) : IDisposable
{
    private readonly ApiFactory _factory = new(db);

    public void Dispose() => _factory.Dispose();

    private static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..Math.Min(30, prefix.Length + 13)];

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonSerializer.Deserialize<T>(text, ApiFactory.Json)!;
    }

    private static async Task<DeviceTypeDto> TypeAsync(HttpClient admin, string code)
    {
        var categories = (await admin.GetFromJsonAsync<List<DeviceCategoryDto>>("/api/registry/categories", ApiFactory.Json))!;
        return categories.SelectMany(c => c.Types).Single(t => t.Code == code);
    }

    private static async Task<RegistryDeviceDetailDto> RegisterAsync(HttpClient admin, string typeCode, string mode, Guid? gateway = null, Guid? project = null)
    {
        var type = await TypeAsync(admin, typeCode);
        var request = new AddRegistryDeviceRequest(Unique("dev"), "Device " + Unique("n"), type.Id, mode, null, "M-100", "SN-" + Unique("s"), "1.0", "Ethernet", "Hall 2", project, gateway, ["Modbus TCP"]);
        return await ReadAsync<RegistryDeviceDetailDto>(await admin.PostAsJsonAsync("/api/registry/devices", request, ApiFactory.Json));
    }

    private static string AnyTypeCode(IEnumerable<DeviceCategoryDto> categories, string mode) => categories.SelectMany(c => c.Types).First(t => t.DefaultIntegrationMode == mode).Code;

    // ------------------------------------------------------------------ categories, types, projects

    [DatabaseFact]
    public async Task Categories_come_from_the_database_and_an_administrator_adds_more()
    {
        var admin = await _factory.CreateAuthenticatedClientAsync();
        var categories = (await admin.GetFromJsonAsync<List<DeviceCategoryDto>>("/api/registry/categories", ApiFactory.Json))!;
        Assert.True(categories.Count >= 12, $"{categories.Count} categories");
        Assert.All(categories.Take(12), c => Assert.NotEmpty(c.Types));

        var code = ("LAB_" + Guid.NewGuid().ToString("N")[..8]).ToUpperInvariant();
        var created = await ReadAsync<DeviceCategoryDto>(await admin.PostAsJsonAsync("/api/registry/categories", new SaveCategoryRequest(code, "Laboratory", "Analysers and balances", 99), ApiFactory.Json));
        Assert.Equal(code, created.Code);
        var type = await ReadAsync<DeviceTypeDto>(await admin.PostAsJsonAsync("/api/registry/device-types",
            new SaveDeviceTypeRequest(created.Id, code + "_BALANCE", "Precision balance", "PROTOCOL_CONNECTED_DEVICE", null), ApiFactory.Json));
        Assert.Equal("PROTOCOL_CONNECTED_DEVICE", type.DefaultIntegrationMode);

        var again = await admin.PostAsJsonAsync("/api/registry/categories", new SaveCategoryRequest(code, "Laboratory", null, 99), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        var wrongMode = await admin.PostAsJsonAsync("/api/registry/device-types", new SaveDeviceTypeRequest(created.Id, code + "_X", "X", "ANY_DEVICE", null), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, wrongMode.StatusCode);
    }

    [DatabaseFact]
    public async Task A_device_without_the_agent_is_registered_with_gateway_project_and_its_limits()
    {
        var admin = await _factory.CreateAuthenticatedClientAsync();
        using var gateway = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId);
        var project = await ReadAsync<ProjectDto>(await admin.PostAsJsonAsync("/api/projects", new SaveProjectRequest(Unique("PRJ").ToUpperInvariant(), "Plant North", "Acme", null, null), ApiFactory.Json));
        var categories = (await admin.GetFromJsonAsync<List<DeviceCategoryDto>>("/api/registry/categories", ApiFactory.Json))!;
        var typeCode = AnyTypeCode(categories, "PROTOCOL_CONNECTED_DEVICE");

        var plc = await RegisterAsync(admin, typeCode, "PROTOCOL_CONNECTED_DEVICE", gateway.DeviceId, project.Id);

        Assert.Equal("PROTOCOL_CONNECTED_DEVICE", plc.Device.IntegrationMode);
        Assert.Equal("Offline", plc.Device.Status);
        Assert.Equal("Unknown", plc.Device.Health); // nothing has read it: its health is not known, and is not shown as healthy
        Assert.Null(plc.Device.LastCommunicationAt);
        Assert.Equal(gateway.DeviceId, plc.Device.GatewayId);
        Assert.Equal(gateway.DeviceId, Assert.Single(plc.Parents).DeviceId);
        Assert.Equal(project.Id, Assert.Single(plc.Projects).ProjectId);
        var local = Assert.Single(plc.Capabilities, c => c.Name == CapabilityNames.LocalAiExecution);
        Assert.Equal(("false", "Administrator"), (local.Value, local.Source));
        Assert.Contains("Modbus TCP", plc.Protocols);

        // The gateway is a device of its own: it lists the PLC below it and is not the PLC.
        var gatewayDetail = (await admin.GetFromJsonAsync<RegistryDeviceDetailDto>($"/api/registry/devices/{gateway.DeviceId}", ApiFactory.Json))!;
        Assert.Equal("NATIVE_EDGE_AGENT", gatewayDetail.Device.IntegrationMode);
        Assert.Equal(plc.Device.Id, Assert.Single(gatewayDetail.Children).DeviceId);
        Assert.Contains(gatewayDetail.Capabilities, c => c.Name == CapabilityNames.Architecture && c.Source == "Discovered" && c.Value == "x64");

        // One gateway per device; a device without the agent cannot be a gateway; no circles; the agent mode is not entered by hand.
        using var second = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId);
        var twoGateways = await admin.PostAsJsonAsync($"/api/registry/devices/{plc.Device.Id}/relationships", new AddRelationshipRequest(second.DeviceId, "Gateway", null), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Conflict, twoGateways.StatusCode);
        var sensor = await RegisterAsync(admin, typeCode, "PROTOCOL_CONNECTED_DEVICE");
        var notAGateway = await admin.PostAsJsonAsync($"/api/registry/devices/{sensor.Device.Id}/relationships", new AddRelationshipRequest(plc.Device.Id, "Gateway", null), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, notAGateway.StatusCode);
        var part = await admin.PostAsJsonAsync($"/api/registry/devices/{sensor.Device.Id}/relationships", new AddRelationshipRequest(plc.Device.Id, "PartOf", null), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.OK, part.StatusCode);
        var circle = await admin.PostAsJsonAsync($"/api/registry/devices/{plc.Device.Id}/relationships", new AddRelationshipRequest(sensor.Device.Id, "PartOf", null), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, circle.StatusCode);
        var type = await TypeAsync(admin, typeCode);
        var asAgent = await admin.PostAsJsonAsync("/api/registry/devices",
            new AddRegistryDeviceRequest(Unique("dev"), "By hand", type.Id, "NATIVE_EDGE_AGENT", null, null, null, null, null, null, null, null, null), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, asAgent.StatusCode);

        // Filters of the registry.
        var inProject = (await admin.GetFromJsonAsync<PagedResult<RegistryDeviceDto>>($"/api/registry/devices?projectId={project.Id}", ApiFactory.Json))!;
        Assert.Equal(plc.Device.Id, Assert.Single(inProject.Items).Id);
        var behindGateway = (await admin.GetFromJsonAsync<PagedResult<RegistryDeviceDto>>($"/api/registry/devices?gatewayId={gateway.DeviceId}", ApiFactory.Json))!;
        Assert.Equal(plc.Device.Id, Assert.Single(behindGateway.Items).Id);
        var byMode = (await admin.GetFromJsonAsync<PagedResult<RegistryDeviceDto>>("/api/registry/devices?integrationMode=PROTOCOL_CONNECTED_DEVICE&pageSize=200", ApiFactory.Json))!;
        Assert.All(byMode.Items, d => Assert.Equal("PROTOCOL_CONNECTED_DEVICE", d.IntegrationMode));
    }

    // ------------------------------------------------------------------ adapters, readings, health, errors

    [DatabaseFact]
    public async Task An_adapter_reads_a_device_and_a_value_that_cannot_be_read_is_stored_without_a_value()
    {
        var admin = await _factory.CreateAuthenticatedClientAsync();
        var catalogue = (await admin.GetFromJsonAsync<AdapterCatalogueDto>("/api/integration/adapters", ApiFactory.Json))!;
        Assert.Contains(catalogue.Entries, e => e.Key == "modbus-tcp" && e.Availability == "Included");
        Assert.Contains(catalogue.Entries, e => e.Key == "opc-ua" && e.Availability == "NotIncluded" && e.Adapter is null);

        await using var meter = new JsonTestDevice("""{ "voltage": 229.4, "relay": true, "serial": "EM-7781" }""");
        var categories = (await admin.GetFromJsonAsync<List<DeviceCategoryDto>>("/api/registry/categories", ApiFactory.Json))!;
        var device = await RegisterAsync(admin, AnyTypeCode(categories, "EXTERNAL_ADAPTER_DEVICE"), "EXTERNAL_ADAPTER_DEVICE");
        var id = device.Device.Id;
        using var settings = JsonDocument.Parse($$"""
            { "url": "{{meter.Url}}", "points": [
              { "metric": "voltage", "path": "voltage", "unit": "V" },
              { "metric": "relay", "path": "relay", "dataType": "boolean" },
              { "metric": "current", "path": "current", "unit": "A" } ] }
            """);

        // Wrong settings are refused with the field that is wrong; an adapter the platform does not have is named as such.
        using var broken = JsonDocument.Parse("""{ "url": "ftp://x", "points": [] }""");
        var refused = await admin.PutAsJsonAsync($"/api/registry/devices/{id}/adapter", new SaveAdapterConfigurationRequest("http-json", broken.RootElement, 5, false, false), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var notIncluded = await admin.PutAsJsonAsync($"/api/registry/devices/{id}/adapter", new SaveAdapterConfigurationRequest("opc-ua", settings.RootElement, 5, false, false), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, notIncluded.StatusCode);
        Assert.Contains("not included", await notIncluded.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // A test connects once and stores nothing.
        var test = await ReadAsync<ConnectionTestDto>(await admin.PostAsJsonAsync($"/api/registry/devices/{id}/adapter/test", new TestConnectionRequest("http-json", settings.RootElement), ApiFactory.Json));
        Assert.True(test.Connected, test.Error?.OriginalError);
        Assert.Equal(229.4, test.Readings.Single(r => r.Metric == "voltage").Number);
        Assert.Empty((await admin.GetFromJsonAsync<List<ReadingDto>>($"/api/registry/devices/{id}/readings/latest", ApiFactory.Json))!);

        var saved = await ReadAsync<AdapterConfigurationDto>(await admin.PutAsJsonAsync($"/api/registry/devices/{id}/adapter", new SaveAdapterConfigurationRequest("http-json", settings.RootElement, 1, true, true), ApiFactory.Json));
        Assert.True(saved.Enabled);
        Assert.Empty(saved.Problems);

        var host = _factory.Services.GetRequiredService<AdapterHost>();
        List<ReadingDto> latest = [];
        for (var attempt = 0; attempt < 60 && latest.Count < 3; attempt++)
        {
            await host.ReconcileAsync(CancellationToken.None);
            await Task.Delay(250);
            latest = (await admin.GetFromJsonAsync<List<ReadingDto>>($"/api/registry/devices/{id}/readings/latest", ApiFactory.Json))!;
        }

        var voltage = latest.Single(r => r.Metric == "voltage");
        Assert.Equal((229.4, "V", "Good", "Number"), (voltage.Number!.Value, voltage.Unit, voltage.Quality, voltage.DataType));
        Assert.True(latest.Single(r => r.Metric == "relay").Flag);
        // The device has no "current": the reading says so. It has no number, and above all not the number zero.
        var current = latest.Single(r => r.Metric == "current");
        Assert.Equal("Bad", current.Quality);
        Assert.Null(current.Number);
        Assert.NotNull(current.Detail);
        Assert.Null(voltage.GatewayId); // read by the platform itself, so no gateway is named

        // The runner stores the readings first and counts them right after: on a slow machine the first snapshot can fall in between.
        DeviceHealthViewDto health = null!;
        for (var attempt = 0; attempt < 40; attempt++)
        {
            await host.ReconcileAsync(CancellationToken.None);
            health = (await admin.GetFromJsonAsync<DeviceHealthViewDto>($"/api/registry/devices/{id}/health", ApiFactory.Json))!;
            if (health.Connection is { ReadingsPublished: >= 3 })
            {
                break;
            }

            await Task.Delay(250);
        }

        Assert.Equal("Online", health.Status);
        Assert.Equal("Connected", health.Connection!.State);
        Assert.True(health.Connection.ReadingsPublished >= 3);
        Assert.DoesNotContain(health.Metrics, m => m.Name.StartsWith("cpu", StringComparison.Ordinal) || m.Name.StartsWith("memory", StringComparison.Ordinal));
        Assert.Contains(health.NotAvailable, n => n.Contains("CPU", StringComparison.Ordinal));
        Assert.NotEmpty(health.History);

        // Discovery records what one read delivered, as discovered, with the note that HTTP cannot identify a device.
        var discovery = await ReadAsync<DiscoveryResultDto>(await admin.PostAsync($"/api/registry/devices/{id}/discover", null));
        var metrics = discovery.Capabilities.Single(c => c.Name == CapabilityNames.Metrics);
        Assert.Equal(("relay,voltage", "Discovered"), (metrics.Value, metrics.Source));
        Assert.Contains(discovery.Notes, n => n.Contains("no way to ask a device who it is", StringComparison.Ordinal));

        // Switched off: the runner stops and the device is no longer shown as connected.
        await ReadAsync<AdapterConfigurationDto>(await admin.PutAsJsonAsync($"/api/registry/devices/{id}/adapter", new SaveAdapterConfigurationRequest("http-json", settings.RootElement, 1, false, true), ApiFactory.Json));
        await host.ReconcileAsync(CancellationToken.None);
        health = (await admin.GetFromJsonAsync<DeviceHealthViewDto>($"/api/registry/devices/{id}/health", ApiFactory.Json))!;
        Assert.Equal(("Offline", "Unknown", "Disconnected"), (health.Status, health.Health, health.Connection!.State));
    }

    [DatabaseFact]
    public async Task A_device_that_does_not_answer_gives_an_error_in_the_common_form_which_can_be_acknowledged()
    {
        var admin = await _factory.CreateAuthenticatedClientAsync();
        var categories = (await admin.GetFromJsonAsync<List<DeviceCategoryDto>>("/api/registry/categories", ApiFactory.Json))!;
        var device = await RegisterAsync(admin, AnyTypeCode(categories, "EXTERNAL_ADAPTER_DEVICE"), "EXTERNAL_ADAPTER_DEVICE");
        var id = device.Device.Id;
        int closedPort;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            closedPort = ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        using var settings = JsonDocument.Parse($$"""{ "url": "http://127.0.0.1:{{closedPort}}/status", "timeoutSeconds": 2, "points": [ { "metric": "voltage", "path": "voltage" } ] }""");
        var test = await ReadAsync<ConnectionTestDto>(await admin.PostAsJsonAsync($"/api/registry/devices/{id}/adapter/test", new TestConnectionRequest("http-json", settings.RootElement), ApiFactory.Json));
        Assert.False(test.Connected);
        Assert.NotNull(test.Error);
        Assert.NotEmpty(test.Error!.OriginalError);

        await ReadAsync<AdapterConfigurationDto>(await admin.PutAsJsonAsync($"/api/registry/devices/{id}/adapter", new SaveAdapterConfigurationRequest("http-json", settings.RootElement, 1, true, false), ApiFactory.Json));
        var host = _factory.Services.GetRequiredService<AdapterHost>();
        PagedResult<PlatformErrorDto> errors = new([], 1, 25, 0);
        for (var attempt = 0; attempt < 80 && errors.TotalCount == 0; attempt++)
        {
            await host.ReconcileAsync(CancellationToken.None);
            await Task.Delay(250);
            errors = (await admin.GetFromJsonAsync<PagedResult<PlatformErrorDto>>($"/api/errors?deviceId={id}", ApiFactory.Json))!;
        }

        var error = Assert.Single(errors.Items);
        Assert.Equal(("adapter", "http-json", "Open", device.Device.Name), (error.Kind, error.AdapterKey, error.Resolution, error.DeviceName));
        Assert.Equal("adapter.http-json", error.Component);
        Assert.NotEmpty(error.ErrorCode);
        Assert.NotEmpty(error.OriginalError);
        Assert.NotEmpty(error.CorrelationId);
        Assert.Equal(device.Device.Category, error.DeviceCategory);

        var health = (await admin.GetFromJsonAsync<DeviceHealthViewDto>($"/api/registry/devices/{id}/health", ApiFactory.Json))!;
        Assert.Equal("Offline", health.Status);
        Assert.Empty(health.LatestReadings); // nothing was read, so nothing is shown

        var summary = (await admin.GetFromJsonAsync<ErrorSummaryDto>("/api/errors/summary", ApiFactory.Json))!;
        Assert.True(summary.Open >= 1);
        var acknowledged = await ReadAsync<PlatformErrorDto>(await admin.PutAsJsonAsync($"/api/errors/adapter/{error.Id}/resolution", new SetResolutionRequest("Acknowledged"), ApiFactory.Json));
        Assert.Equal("Acknowledged", acknowledged.Resolution);
        Assert.NotNull(acknowledged.ResolvedAt);
        var open = (await admin.GetFromJsonAsync<PagedResult<PlatformErrorDto>>($"/api/errors?deviceId={id}&resolution=Open&severity={error.Severity}&kind=adapter", ApiFactory.Json))!;
        Assert.DoesNotContain(open.Items, e => e.Id == error.Id);

        await admin.DeleteAsync($"/api/registry/devices/{id}/adapter");
        await host.ReconcileAsync(CancellationToken.None);
    }

    // ------------------------------------------------------------------ model inspection and compatibility

    private static async Task<(ModelDto Model, ModelVersionDto Version)> UploadAsync(HttpClient admin, byte[] file, string inputSpec, string outputSpec)
    {
        var model = await ReadAsync<ModelDto>(await admin.PostAsJsonAsync("/api/models", new CreateModelRequest(Unique("uni-ae"), "Auto-encoder", "anomaly-detection"), ApiFactory.Json));
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(content, "file", "model.onnx");
        form.Add(new StringContent("1.0.0"), "version");
        form.Add(new StringContent(inputSpec), "inputSpec");
        form.Add(new StringContent(outputSpec), "outputSpec");
        form.Add(new StringContent(SyntheticModels.GatewayX64ClassId.ToString()), "targetDeviceClassIds");
        var version = await ReadAsync<ModelVersionDto>(await admin.PostAsync($"/api/models/{model.Id}/versions", form));
        return (model, version);
    }

    [DatabaseFact]
    public async Task The_uploaded_file_is_read_and_compatibility_follows_what_is_known_never_what_is_assumed()
    {
        var admin = await _factory.CreateAuthenticatedClientAsync();
        var file = new OnnxModelBuilder { Features = SensorSources.SystemFeatureCount, Hidden = 4, Seed = Random.Shared.Next(), InputName = "input", OutputName = "score" }.Build();
        var (model, version) = await UploadAsync(admin, file, """[{"name":"input","dtype":"float32","shape":[-1,10]}]""", """[{"name":"score","dtype":"float32","shape":[-1,1]}]""");

        var inspection = (await admin.GetFromJsonAsync<ModelInspectionDto>($"/api/models/{model.Id}/versions/{version.Id}/inspection", ApiFactory.Json))!;
        Assert.True(inspection.Inspected);
        Assert.Equal("edgeai-modelforge", inspection.ProducerName);
        Assert.Equal("input", Assert.Single(inspection.Inputs).Name);
        Assert.Equal(10, inspection.Inputs[0].Shape!.Value.EnumerateArray().Last().GetInt64());
        Assert.Contains(inspection.Opsets!.Value.EnumerateArray(), o => o.GetProperty("domain").GetString() == "ai.onnx" && o.GetProperty("version").GetInt64() == 13);
        Assert.Contains(inspection.Validation, v => v.Check == "structure" && v.Outcome == "Pass");
        Assert.Contains(inspection.Validation, v => v.Check == "declared_inputs" && v.Outcome == "Pass");
        Assert.Contains(inspection.Validation, v => v.Check == "declared_outputs" && v.Outcome == "Pass");

        using var agent = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId);
        using var deviceClient = DeviceEnroller.DeviceClient(_factory, agent);

        // The agent has not said which runtime it carries, and has sent no resource sample: operator set and storage are not known.
        var unknown = await ReadAsync<DeviceCompatibilityDto>(await admin.PostAsync($"/api/compatibility/{version.Id}/devices/{agent.DeviceId}", null));
        Assert.True(unknown.Result == "COMPATIBILITY_UNKNOWN", unknown.Result + ": " + string.Join(" | ", unknown.Checks.Select(c => $"{c.Check}:{c.Outcome}:{c.Reason}")));
        Assert.Contains(unknown.Checks, c => c.Check == "operator_set" && c.Outcome == "Unknown");
        Assert.Contains(unknown.Checks, c => c.Check == "storage" && c.Outcome == "Unknown");
        Assert.DoesNotContain(unknown.Checks, c => c.Outcome == "Fail");

        // It reports its runtime with the heartbeat; an unverified note about storage is not enough.
        var heartbeat = new Heartbeat("1.2.0", 60, null, 0, DateTimeOffset.UtcNow, SensorSources.System, false, new RuntimeInfo("onnxruntime", "1.20.1", ["CPUExecutionProvider"]));
        Assert.True((await deviceClient.PostAsJsonAsync("/api/agent/heartbeat", heartbeat, ApiFactory.Json)).IsSuccessStatusCode);
        await ReadAsync<RegistryDeviceDetailDto>(await admin.PutAsJsonAsync($"/api/registry/devices/{agent.DeviceId}/capabilities", new SetCapabilityRequest(CapabilityNames.StorageFreeMb, "40000", "Unverified"), ApiFactory.Json));
        var unverified = await ReadAsync<DeviceCompatibilityDto>(await admin.PostAsync($"/api/compatibility/{version.Id}/devices/{agent.DeviceId}", null));
        Assert.Equal("COMPATIBILITY_UNKNOWN", unverified.Result);
        Assert.Contains(unverified.Checks, c => c.Check == "operator_set" && c.Outcome == "Pass");
        Assert.Contains(unverified.Checks, c => c.Check == "capability_source" && c.Outcome == "Unknown" && c.Reason.Contains("unverified", StringComparison.Ordinal));

        // Confirmed by an administrator: every check has its fact, and the model runs on the device itself.
        await ReadAsync<RegistryDeviceDetailDto>(await admin.PutAsJsonAsync($"/api/registry/devices/{agent.DeviceId}/capabilities", new SetCapabilityRequest(CapabilityNames.StorageFreeMb, "40000", "Administrator"), ApiFactory.Json));
        var direct = await ReadAsync<DeviceCompatibilityDto>(await admin.PostAsync($"/api/compatibility/{version.Id}/devices/{agent.DeviceId}", null));
        Assert.True(direct.Result == "DIRECT_EXECUTION_SUPPORTED", string.Join(" | ", direct.Checks.Select(c => $"{c.Check}:{c.Outcome}:{c.Reason}")));
        Assert.Equal(("Direct", agent.DeviceId), (direct.ExecutionPath, direct.ExecutionDeviceId!.Value));
        Assert.Contains(direct.Checks, c => c.Check == "input_data" && c.Outcome == "Pass");
        var detail = (await admin.GetFromJsonAsync<RegistryDeviceDetailDto>($"/api/registry/devices/{agent.DeviceId}", ApiFactory.Json))!;
        Assert.Contains(detail.Capabilities, c => c.Name == CapabilityNames.OnnxRuntimeVersion && c.Value == "1.20.1" && c.Source == "Discovered");

        // A manufacturer's figure is used, and named.
        await ReadAsync<RegistryDeviceDetailDto>(await admin.PutAsJsonAsync($"/api/registry/devices/{agent.DeviceId}/capabilities", new SetCapabilityRequest(CapabilityNames.StorageFreeMb, "40000", "Manufacturer"), ApiFactory.Json));
        var warned = await ReadAsync<DeviceCompatibilityDto>(await admin.PostAsync($"/api/compatibility/{version.Id}/devices/{agent.DeviceId}", null));
        Assert.Equal("COMPATIBLE_WITH_WARNING", warned.Result);

        // A device that cannot run a model: without a gateway there is nowhere to run it.
        var categories = (await admin.GetFromJsonAsync<List<DeviceCategoryDto>>("/api/registry/categories", ApiFactory.Json))!;
        var sensor = await RegisterAsync(admin, AnyTypeCode(categories, "PROTOCOL_CONNECTED_DEVICE"), "PROTOCOL_CONNECTED_DEVICE");
        var alone = await ReadAsync<DeviceCompatibilityDto>(await admin.PostAsync($"/api/compatibility/{version.Id}/devices/{sensor.Device.Id}", null));
        Assert.Equal(("INCOMPATIBLE", "None"), (alone.Result, alone.ExecutionPath));
        Assert.Null(alone.ExecutionDeviceId);

        // With a gateway the model would run there, for the sensor: the gateway is the executor, the sensor stays the source.
        await ReadAsync<RegistryDeviceDetailDto>(await admin.PostAsJsonAsync($"/api/registry/devices/{sensor.Device.Id}/relationships", new AddRelationshipRequest(agent.DeviceId, "Gateway", null), ApiFactory.Json));
        var viaGateway = await ReadAsync<DeviceCompatibilityDto>(await admin.PostAsync($"/api/compatibility/{version.Id}/devices/{sensor.Device.Id}", null));
        Assert.Equal("Gateway", viaGateway.ExecutionPath);
        Assert.Equal(sensor.Device.Id, viaGateway.DeviceId);
        Assert.Equal("INCOMPATIBLE", viaGateway.Result); // no mapping from its metrics to the model input yet
        Assert.Contains(viaGateway.Checks, c => c.Check == "input_data" && c.Outcome == "Fail" && c.Reason.Contains("No mapping", StringComparison.Ordinal));
        Assert.Contains(viaGateway.Checks, c => c.Check == "data_source_connectivity" && c.Outcome == "Unknown");

        // A mapping with the wrong number of values is stored and reported as not fitting the model input.
        var mapping = await ReadAsync<InputMappingDto>(await admin.PutAsJsonAsync($"/api/registry/devices/{sensor.Device.Id}/mappings",
            new SaveInputMappingRequest(model.Id, "input", [new InputFieldDto("temperature", 0.1, 0, "C"), new InputFieldDto("pressure")]), ApiFactory.Json));
        Assert.Contains(mapping.Problems, p => p.Contains("10 values", StringComparison.Ordinal));

        var stored = (await admin.GetFromJsonAsync<List<DeviceCompatibilityDto>>($"/api/compatibility?versionId={version.Id}", ApiFactory.Json))!;
        Assert.Equal(2, stored.Count);
        var many = await ReadAsync<List<DeviceCompatibilityDto>>(await admin.PostAsJsonAsync($"/api/compatibility/{version.Id}", new EvaluateCompatibilityRequest([agent.DeviceId, sensor.Device.Id], null, null), ApiFactory.Json));
        Assert.Equal(2, many.Count);
    }

    [DatabaseFact]
    public async Task A_file_that_differs_from_its_registration_is_reported_and_never_called_compatible()
    {
        var admin = await _factory.CreateAuthenticatedClientAsync();
        var file = new OnnxModelBuilder { Features = 10, Hidden = 4, Seed = Random.Shared.Next(), InputName = "sensors", OutputName = "score" }.Build();
        var (model, version) = await UploadAsync(admin, file, """[{"name":"input","dtype":"float32","shape":[-1,16]}]""", """[{"name":"score","dtype":"float32","shape":[-1]}]""");

        var inspection = (await admin.GetFromJsonAsync<ModelInspectionDto>($"/api/models/{model.Id}/versions/{version.Id}/inspection", ApiFactory.Json))!;
        var declared = inspection.Validation.Single(v => v.Check == "declared_inputs");
        Assert.Equal("Fail", declared.Outcome);
        Assert.Contains("\"sensors\"", declared.Detail, StringComparison.Ordinal);

        using var agent = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId);
        var result = await ReadAsync<DeviceCompatibilityDto>(await admin.PostAsync($"/api/compatibility/{version.Id}/devices/{agent.DeviceId}", null));
        Assert.Equal("INCOMPATIBLE", result.Result);
        Assert.Contains(result.Checks, c => c.Check == "model_validation" && c.Outcome == "Fail");

        var again = await ReadAsync<ModelInspectionDto>(await admin.PostAsync($"/api/models/{model.Id}/versions/{version.Id}/inspect", null));
        Assert.Equal(inspection.Validation.Count, again.Validation.Count);
    }
}
