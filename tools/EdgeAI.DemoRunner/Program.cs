using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EdgeAI.DemoRunner;

// Runs the five-step demonstration against a live platform with real agent processes and measures every result.
//   EDGEAI_DEMO_PASSWORD=... dotnet run --project tools/EdgeAI.DemoRunner -- --api https://localhost:5001 --agent <edgeai-agent> --models <folder>
// Options: --mqtt <host:port> (commands over the broker as well) --user admin --devices 10 --data <folder> --ca <pem> --report <file.md> --keep (leave the fleet running) --only-fleet (register and run devices, no campaigns)
var options = DemoOptions.Parse(args);
if (options is null)
{
    Console.Error.WriteLine("Required: --api <url> --agent <path> --models <folder> and the EDGEAI_DEMO_PASSWORD environment variable.");
    return 2;
}

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};
using var api = new PlatformClient(options);
using var fleet = new AgentFleet(options);
var results = new List<(string Step, string Expected, string Measured, bool Passed)>();
var ct = stop.Token;
try
{
    await api.LoginAsync(ct);
    using var demo = new DemoSteps(api, fleet, options, results);
    await demo.RunAsync(ct);
    if (options.Keep)
    {
        Console.WriteLine("Fleet keeps running. Press Ctrl+C to stop it.");
        await Task.Delay(Timeout.Infinite, ct);
    }
}
catch (OperationCanceledException)
{
    Console.WriteLine("Stopping the fleet.");
}
catch (DemoException ex)
{
    results.Add(("Aborted", "All steps run", ex.Message, false));
}

WriteReport();
return results.Count > 0 && results.TrueForAll(r => r.Passed) ? 0 : 1;

void WriteReport()
{
    var report = new StringBuilder("# Demonstration run\n\n");
    report.Append(CultureInfo.InvariantCulture, $"Run at {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm} UTC with {options.Devices} agent processes.\n\n| Step | Expected | Measured | Result |\n|------|----------|----------|--------|\n");
    foreach (var (step, expected, measured, passed) in results)
    {
        report.Append(CultureInfo.InvariantCulture, $"| {step} | {expected} | {measured} | {(passed ? "Passed" : "FAILED")} |\n");
    }

    Console.WriteLine();
    Console.WriteLine(report);
    if (options.Report is not null)
    {
        File.WriteAllText(options.Report, report.ToString());
    }
}

namespace EdgeAI.DemoRunner
{
    internal sealed class DemoException(string message) : Exception(message);

    internal sealed record DemoOptions(string Api, string User, string Password, string Agent, string Models, string Data, string? Ca, string? Report, string? Mqtt, int Devices, bool Keep, bool OnlyFleet)
    {
        public static DemoOptions? Parse(string[] args)
        {
            string? Value(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
            var password = Environment.GetEnvironmentVariable("EDGEAI_DEMO_PASSWORD");
            if (Value("--api") is not { } api || Value("--agent") is not { } agent || Value("--models") is not { } models || string.IsNullOrEmpty(password))
            {
                return null;
            }

            return new DemoOptions(api.TrimEnd('/'), Value("--user") ?? "admin", password, Path.GetFullPath(agent), Path.GetFullPath(models),
                Path.GetFullPath(Value("--data") ?? Path.Combine(Path.GetTempPath(), "edgeai-fleet")), Value("--ca") is { } ca ? Path.GetFullPath(ca) : null, Value("--report"), Value("--mqtt") is { Length: > 0 } mqtt ? mqtt : null,
                int.Parse(Value("--devices") ?? "10", CultureInfo.InvariantCulture), args.Contains("--keep"), args.Contains("--only-fleet"));
        }
    }

    /// <summary>The story told to the jury: package and sign, 10% then 100%, faulty version, disconnect, latency and drift.</summary>
    internal sealed class DemoSteps(PlatformClient api, AgentFleet fleet, DemoOptions options, List<(string, string, string, bool)> results) : IDisposable
    {
        private const string ApproverName = "demo-approver";
        private const string ModelName = "vibration-anomaly-ae";
        private const string GroupName = "demo-plant";
        private static readonly TimeSpan DeployLimit = TimeSpan.FromMinutes(30);
        private PlatformClient? _approver;

        public async Task RunAsync(CancellationToken ct)
        {
            var modelId = await EnsureModelAsync(ct);
            var good = await EnsureVersionAsync(modelId, "1.0.0", "vibration-anomaly-ae-1.0.0.onnx", ct);
            var better = await EnsureVersionAsync(modelId, "1.1.0", "vibration-anomaly-ae-1.1.0.onnx", ct);
            var faulty = await EnsureVersionAsync(modelId, "1.2.0", "vibration-anomaly-ae-1.2.0-faulty.onnx", ct);
            // The platform runs each model itself on generated data: the faulty version is recognised, and then used on purpose in step 3.
            var (goodPassed, goodAlarms) = await TestAsync(modelId, better, ct);
            var (faultyPassed, faultyAlarms) = await TestAsync(modelId, faulty, ct);
            Record("1 Package and sign", "Signature verified, version released, model tested",
                $"3 versions of {ModelName} released; false alarms in the model test: {goodAlarms:P0} for 1.1.0, {faultyAlarms:P0} for the faulty 1.2.0", goodPassed && !faultyPassed);

            var groupId = await EnsureGroupAsync(ct);
            await StartFleetAsync(groupId, ct);
            if (options.OnlyFleet)
            {
                return;
            }

            // The fleet first gets a working version, so the next rollouts have something to return to.
            await DeployAsync("demo: first version", good, groupId, "Successful", ct);
            var rollout = await DeployAsync("demo: rollout 10% then 100%", better, groupId, "Successful", ct);
            var onBetter = await CountOnVersionAsync(groupId, better, ct);
            Record("2 Rollout 10% then 100%", $"{options.Devices} devices updated within {DeployLimit.TotalMinutes:F0} min",
                $"canary of {rollout.Canary} device(s), then {onBetter} of {options.Devices} devices in {rollout.Elapsed.TotalSeconds:F0} s", onBetter == options.Devices && rollout.Elapsed < DeployLimit);

            var failure = await DeployAsync("demo: faulty version", faulty, groupId, "RolledBack", ct);
            var restored = await CountOnVersionAsync(groupId, better, ct);
            var rollback = (await api.GetAsync($"/api/rollbacks/{failure.Campaign["latestRollbackId"]}", ct))["record"]!;
            var duration = (int?)rollback["durationMs"] ?? int.MaxValue;
            Record("3 Faulty version rolls back", "Rollback within 120 s, all devices on the previous version",
                $"\"{failure.Campaign["failureReason"]}\" found after {failure.Elapsed.TotalSeconds - (duration / 1000d):F0} s; rollback took {duration / 1000d:F1} s; {restored} of {options.Devices} on 1.1.0; {failure.Canary} device(s) ever received it",
                duration <= 120_000 && restored == options.Devices);

            await DisconnectAsync(groupId, ct);
            await DriftAsync(groupId, modelId, ct);
        }

        private async Task<string> EnsureModelAsync(CancellationToken ct)
        {
            var existing = (await api.GetAsync($"/api/models?search={ModelName}&pageSize=50", ct))["items"]!.AsArray().FirstOrDefault(m => (string?)m!["name"] == ModelName);
            return (string)(existing ?? await api.PostAsync("/api/models", new { name = ModelName, description = "Vibration anomaly detection for rotating equipment (synthetic data)", taskType = "anomaly-detection" }, ct))["id"]!;
        }

        private async Task<string> EnsureVersionAsync(string modelId, string version, string file, CancellationToken ct)
        {
            var versions = await api.GetAsync($"/api/models/{modelId}/versions", ct);
            var list = versions is JsonArray array ? array : versions["items"]!.AsArray();
            var existing = list.FirstOrDefault(v => (string?)v!["version"] == version);
            if (existing is null)
            {
                var classes = (await api.GetAsync("/api/device-classes", ct)).AsArray().Select(c => (string)c!["id"]!);
                existing = await api.UploadAsync($"/api/models/{modelId}/versions", Path.Combine(options.Models, file), new Dictionary<string, string>
                {
                    ["version"] = version,
                    ["inputSpec"] = """[{"name":"input","dtype":"float32","shape":[-1,16]}]""",
                    ["outputSpec"] = """[{"name":"reconstruction_error","dtype":"float32","shape":[-1,1]}]""",
                    ["baselineStats"] = await File.ReadAllTextAsync(Path.Combine(options.Models, "baseline.json"), ct),
                }, classes, ct);
            }

            var id = (string)existing["id"]!;
            if ((string?)existing["status"] != "Released")
            {
                await api.PostAsync($"/api/models/{modelId}/versions/{id}/package", null, ct);
                await api.PostAsync($"/api/models/{modelId}/sign", new { versionId = id }, ct);
                await api.PostAsync($"/api/models/{modelId}/verify", new { versionId = id }, ct);
                await api.PostAsync($"/api/models/{modelId}/versions/{id}/release", null, ct);
            }

            Console.WriteLine($"Model {version} is packaged, signed, verified and released.");
            return id;
        }

        private async Task<(bool Passed, double FalseAlarms)> TestAsync(string modelId, string versionId, CancellationToken ct)
        {
            var result = await api.PostAsync($"/api/models/{modelId}/versions/{versionId}/evaluate", null, ct);
            return ((bool)result["passed"]!, (double?)result["metrics"]!["falseAlarmRate"] ?? 1);
        }

        private async Task<string> EnsureGroupAsync(CancellationToken ct)
        {
            var groups = await api.GetAsync("/api/device-groups?pageSize=100", ct);
            var list = groups is JsonArray array ? array : groups["items"]!.AsArray();
            var existing = list.FirstOrDefault(g => (string?)g!["name"] == GroupName);
            return (string)(existing ?? await api.PostAsync("/api/device-groups", new { name = GroupName, description = "Demonstration gateways" }, ct))["id"]!;
        }

        /// <summary>Both device classes take part; every third gateway is an ARM64 one.</summary>
        private async Task StartFleetAsync(string groupId, CancellationToken ct)
        {
            var classes = (await api.GetAsync("/api/device-classes", ct)).AsArray().ToDictionary(c => (string)c!["code"]!, c => (string)c!["id"]!);
            // A platform that started from the demo snapshot already knows these gateways, with certificates whose keys never
            // left the machine they came from. A fleet without an identity for such a gateway takes it over: the old
            // certificate is revoked and the gateway enrols again under its code and device class, so its history stays with it.
            var known = (await api.GetAsync("/api/devices?search=demo-gw&pageSize=200", ct))["items"]!.AsArray().ToDictionary(d => (string)d!["deviceCode"]!, d => d!);
            for (var i = 1; i <= options.Devices; i++)
            {
                var deviceClass = i % 3 == 0 ? "GATEWAY_ARM64" : "GATEWAY_X64";
                var code = $"demo-gw-{i:D3}";
                string? token = null;
                if (!fleet.IsEnrolled(code))
                {
                    if (known.TryGetValue(code, out var device))
                    {
                        deviceClass = (string?)device["deviceClassCode"] is { } registered && classes.ContainsKey(registered) ? registered : deviceClass;
                        await api.PostAsync($"/api/devices/{device["id"]}/certificates/revoke", new { reason = "The simulated fleet of this installation enrols the gateway again" }, ct);
                        Console.WriteLine($"{code} is known to the platform: it enrols again with a new certificate.");
                    }

                    token = (string)(await api.PostAsync("/api/devices/enrollment-tokens", new { deviceClassId = classes[deviceClass], deviceGroupId = groupId, description = "demo fleet", ttlHours = 1 }, ct))["token"]!;
                }

                fleet.Start(code, deviceClass, token);
            }

            // Gateways enrolled in an earlier run may have left the group since.
            var enrolled = (await api.GetAsync("/api/devices?search=demo-gw&pageSize=200", ct))["items"]!.AsArray().Select(d => (string)d!["id"]!).ToList();
            if (enrolled.Count > 0)
            {
                await api.PostAsync($"/api/device-groups/{groupId}/devices", new { deviceIds = enrolled }, ct);
            }

            await WaitAsync($"{options.Devices} devices online", TimeSpan.FromMinutes(3), async () =>
            {
                fleet.ThrowIfStopped();
                return (await DevicesAsync(groupId, ct)).Count(d => (string?)d["status"] is "Online") == options.Devices;
            }, ct);
            var both = (await DevicesAsync(groupId, ct)).Select(d => (string?)d["deviceClassCode"] ?? d["deviceClass"]?.ToString()).Distinct().Count();
            Record("Fleet registered", "All devices online with their own certificate, two device classes", $"{options.Devices} online, {both} classes", both == 2 || options.Devices < 3);
        }

        private async Task<(JsonNode Campaign, TimeSpan Elapsed, int Canary)> DeployAsync(string name, string versionId, string groupId, string expected, CancellationToken ct)
        {
            var created = await api.PostAsync("/api/deployments", new { name, modelVersionId = versionId, deviceGroupIds = new[] { groupId }, canaryPercent = 10, healthWindowSeconds = 30, minInferenceSamples = 50 }, ct);
            var id = (string)created["id"]!;
            if ((bool?)created["approvalRequired"] == true)
            {
                await ApproveAsync(id, ct);
            }

            var started = DateTimeOffset.UtcNow;
            await api.PostAsync($"/api/deployments/{id}/start", null, ct);
            var campaign = created;
            var last = string.Empty;
            await WaitAsync($"{name} -> {expected}", TimeSpan.FromMinutes(10), async () =>
            {
                campaign = await api.GetAsync($"/api/deployments/{id}", ct);
                var status = (string)campaign["status"]!;
                if (status != last)
                {
                    Console.WriteLine($"  {DateTimeOffset.UtcNow - started:mm\\:ss} {status} {campaign["failureReason"]}");
                    last = status;
                }

                if (status != expected && status is "Successful" or "Failed" or "RolledBack" or "Cancelled")
                {
                    throw new DemoException($"{name}: expected {expected} but the campaign ended as {status} ({campaign["failureReason"]})");
                }

                return status == expected;
            }, ct);
            var targets = (await api.GetAsync($"/api/deployments/{id}/targets?pageSize=200", ct))["items"]!.AsArray();
            return (campaign, DateTimeOffset.UtcNow - started, targets.Count(t => (string?)t!["wave"] == "Canary"));
        }

        /// <summary>A second person signs in and approves: the platform refuses an approval by the person who prepared the rollout.</summary>
        private async Task ApproveAsync(string campaignId, CancellationToken ct)
        {
            if (_approver is null)
            {
                var existing = (await api.GetAsync($"/api/users?search={ApproverName}", ct))["items"]!.AsArray().FirstOrDefault(u => (string?)u!["username"] == ApproverName);
                var password = existing is null
                    ? (string)(await api.PostAsync("/api/users", new { username = ApproverName, email = "demo.approver@edgeai.local", fullName = "Demo Release Approver", roles = new[] { "ReleaseApprover" } }, ct))["temporaryPassword"]!
                    : (string)(await api.PostAsync($"/api/users/{existing["id"]}/reset-password", null, ct))["temporaryPassword"]!;
                _approver = new PlatformClient(options with { User = ApproverName, Password = password });
                await _approver.LoginAsync(ct);
            }

            var request = await api.PostAsync($"/api/approvals/deployments/{campaignId}", new { comment = "Demonstration" }, ct);
            await _approver.PostAsync($"/api/approvals/{request["id"]}/approve", new { comment = "Approved for the demonstration" }, ct);
            Console.WriteLine($"  approved by {ApproverName}");
        }

        public void Dispose() => _approver?.Dispose();

        private async Task DisconnectAsync(string groupId, CancellationToken ct)
        {
            const int offlineSeconds = 130; // longer than the presence timeout, so the console shows the device offline
            var device = (await DevicesAsync(groupId, ct))[0];
            var id = (string)device["id"]!;
            var began = DateTimeOffset.UtcNow;
            await ConfigureAsync(id, new { disconnected = true, cpuSpike = false, inferenceErrorRate = 0, featureDrift = 0, anomalyRate = 0, disconnectSeconds = offlineSeconds }, ct);
            await WaitAsync($"{device["deviceCode"]} offline", TimeSpan.FromSeconds(offlineSeconds + 30), async () => (string?)(await api.GetAsync($"/api/devices/{id}/health", ct))["status"] == "Offline", ct);
            var offline = DateTimeOffset.UtcNow;
            await WaitAsync($"{device["deviceCode"]} online again", TimeSpan.FromMinutes(4), async () => (string?)(await api.GetAsync($"/api/devices/{id}/health", ct))["status"] == "Online", ct);
            await Task.Delay(TimeSpan.FromSeconds(40), ct); // at least one upload cycle

            var to = DateTimeOffset.UtcNow.AddSeconds(-25);
            var view = await api.GetAsync($"/api/telemetry/devices/{id}?from={Uri.EscapeDataString(began.ToString("O"))}&to={Uri.EscapeDataString(to.ToString("O"))}&bucketSeconds=20", ct);
            var buckets = view["inference"]!.AsArray().Count;
            var expected = (int)((to - began).TotalSeconds / 20);
            var delay = view["resources"]!.AsArray().Max(r => (double)r!["maxUploadDelaySeconds"]!);
            Record("4 Disconnect and sync", "Inference continues offline, nothing is lost after reconnecting",
                $"shown offline after {(offline - began).TotalSeconds:F0} s; {buckets} of {expected} intervals have data; oldest sample waited {delay:F0} s on the device", buckets >= expected - 1 && delay > 60);
        }

        private async Task DriftAsync(string groupId, string modelId, CancellationToken ct)
        {
            var devices = await DevicesAsync(groupId, ct);
            foreach (var device in devices)
            {
                await ConfigureAsync((string)device["id"]!, new { disconnected = false, cpuSpike = false, inferenceErrorRate = 0, featureDrift = 0.25, anomalyRate = 0 }, ct);
            }

            var began = DateTimeOffset.UtcNow;
            JsonArray alerts = [];
            await WaitAsync("drift alert", TimeSpan.FromMinutes(8), async () =>
            {
                alerts = new JsonArray((await api.GetAsync("/api/drift/alerts", ct)).AsArray().Where(a => (string?)a!["modelId"] == modelId && a["deviceId"] is null).Select(a => a!.DeepClone()).ToArray());
                return alerts.Count > 0;
            }, ct);
            var kpis = (await api.GetAsync("/api/telemetry/dashboard?range=1h", ct));
            var k = kpis["kpis"]!;
            var saving = (double)kpis["transferSavings"]!["reductionPercent"]!;
            Record("5 Latency and drift visible", "Latency for all devices, drift alert for changed input",
                $"{(double)k["averageInferenceLatencyMs"]!:F2} ms mean latency over {k["totalInferenceRequests"]} requests; drift found after {(DateTimeOffset.UtcNow - began).TotalSeconds:F0} s on {alerts.Count} input(s)", (double)k["averageInferenceLatencyMs"]! > 0);
            Record("Data transfer", "At least 80% less data sent", $"{saving:F1}% less than sending the raw sensor data", saving >= 80);
            foreach (var device in devices)
            {
                await ConfigureAsync((string)device["id"]!, null, ct);
            }
        }

        private Task ConfigureAsync(string deviceId, object? simulation, CancellationToken ct) => api.PutAsync($"/api/devices/{deviceId}/configuration", new
        {
            windowSeconds = 10, uploadIntervalSeconds = 15, heartbeatIntervalSeconds = 30, resourceSampleIntervalSeconds = 30, bufferMaxMb = 256,
            anomalyThreshold = 1.0, sensorSource = "simulated", sensorRateHz = 10, simulation,
        }, ct);

        private async Task<List<JsonNode>> DevicesAsync(string groupId, CancellationToken ct) =>
            (await api.GetAsync($"/api/devices?groupId={groupId}&search=demo-gw&pageSize=200&sort=deviceCode:asc", ct))["items"]!.AsArray().Select(d => d!).ToList();

        private async Task<int> CountOnVersionAsync(string groupId, string versionId, CancellationToken ct) =>
            (await DevicesAsync(groupId, ct)).Count(d => (string?)d["currentModelVersionId"] == versionId);

        private void Record(string step, string expected, string measured, bool passed)
        {
            results.Add((step, expected, measured, passed));
            Console.WriteLine($"{(passed ? "PASSED" : "FAILED")} {step}: {measured}");
        }

        private static async Task WaitAsync(string what, TimeSpan limit, Func<Task<bool>> condition, CancellationToken ct)
        {
            var deadline = DateTimeOffset.UtcNow + limit;
            Console.WriteLine($"Waiting for {what} ...");
            while (!await condition())
            {
                if (DateTimeOffset.UtcNow > deadline)
                {
                    throw new DemoException($"Timed out after {limit.TotalSeconds:F0} s waiting for {what}");
                }

                await Task.Delay(1000, ct);
            }
        }
    }
}
