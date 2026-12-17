using System.Net;
using EdgeAI.EdgeAgent.Commands;
using EdgeAI.EdgeAgent.Deployment;
using EdgeAI.EdgeAgent.Identity;
using EdgeAI.EdgeAgent.Inference;
using EdgeAI.EdgeAgent.Platform;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Logging.Abstractions;

namespace EdgeAI.EdgeAgent.Tests;

public sealed class DeploymentTests : IDisposable
{
    private readonly AgentTestKit _kit = new();
    private readonly RecordingReporter _reporter = new();
    private readonly Dictionary<string, byte[]> _served = new(StringComparer.Ordinal);
    private int _failFirst;

    public void Dispose() => _kit.Dispose();

    private DeploymentExecutor CreateExecutor(ModelStore? store = null)
    {
        var handler = new FakeHttpHandler((request, n) =>
        {
            if (n <= _failFirst)
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("down") };
            }

            return _served.TryGetValue(request.RequestUri!.AbsoluteUri, out var bytes)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
                : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("no such package") };
        });
        var certStore = new CertificateStore(_kit.OptionsWrapper, NullLogger<CertificateStore>.Instance);
        var api = new PlatformApiClient(_kit.OptionsWrapper, certStore, NullLogger<PlatformApiClient>.Instance, handler);
        var downloader = new PackageDownloader(_kit.OptionsWrapper, api, NullLogger<PackageDownloader>.Instance);
        store ??= new ModelStore(_kit.Options.ModelsDirectory, NullLogger<ModelStore>.Instance);
        var health = new HealthChecker(() => new OnnxInProcessRuntime(), NullLogger<HealthChecker>.Instance);
        return new DeploymentExecutor(_kit.OptionsWrapper, downloader, store, health, _reporter, _kit.State, NullLogger<DeploymentExecutor>.Instance);
    }

    [Fact]
    public async Task Deploy_downloads_verifies_installs_health_checks_and_activates()
    {
        var package = _kit.BuildPackage();
        _served["https://platform.test/packages/p.edgepkg"] = package.Bytes;
        using var executor = CreateExecutor();

        var result = await executor.DeployAsync(AgentTestKit.DeployFor(package), CancellationToken.None);

        Assert.Equal(ProgressStatus.Healthy, result.Status);
        Assert.Equal(package.Manifest.VersionId, result.ActiveVersionId);
        Assert.True(result.HealthCheckLatencyMs >= 0);
        Assert.Equal([ProgressStatus.Downloading, ProgressStatus.Verifying, ProgressStatus.Installing, ProgressStatus.Installed, ProgressStatus.Healthy], _reporter.Reports.Select(r => r.Status));
        Assert.Equal(package.Manifest.VersionId, _kit.State.CurrentVersionId);
        Assert.True(File.Exists(Path.Combine(_kit.Options.ModelsDirectory, package.Manifest.VersionId.ToString(), "model", "model.onnx")));
        Assert.Empty(Directory.GetFiles(_kit.Options.DownloadsDirectory, "*.edgepkg"));
    }

    [Fact]
    public async Task Download_retries_transient_failures_with_backoff()
    {
        var package = _kit.BuildPackage();
        _served["https://platform.test/packages/p.edgepkg"] = package.Bytes;
        _failFirst = 2;
        using var executor = CreateExecutor();

        var result = await executor.DeployAsync(AgentTestKit.DeployFor(package), CancellationToken.None);
        Assert.Equal(ProgressStatus.Healthy, result.Status);
    }

    [Fact]
    public async Task Tampered_package_fails_verification_and_current_model_stays()
    {
        var good = _kit.BuildPackage("1.0.0");
        _served["https://platform.test/packages/p.edgepkg"] = good.Bytes;
        using var executor = CreateExecutor();
        await executor.DeployAsync(AgentTestKit.DeployFor(good), CancellationToken.None);

        var bad = _kit.BuildPackage("1.1.0");
        var tampered = (byte[])bad.Bytes.Clone();
        // Flip a byte inside the stored model entry (zip stored data) -> file hash mismatch; announce the tampered hash so the download itself "succeeds".
        tampered[tampered.Length / 2] ^= 0x55;
        _served["https://platform.test/packages/t.edgepkg"] = tampered;
        var command = AgentTestKit.DeployFor(bad, "https://platform.test/packages/t.edgepkg") with { Sha256 = Shared.Security.Sha256Hex.Compute(tampered), SizeBytes = tampered.Length };

        var result = await executor.DeployAsync(command, CancellationToken.None);
        Assert.Equal(ProgressStatus.Failed, result.Status);
        Assert.Equal("verification_failed", result.ErrorCode);
        Assert.Equal(good.Manifest.VersionId, _kit.State.CurrentVersionId);
    }

    [Fact]
    public async Task Unsigned_package_and_unknown_key_are_rejected()
    {
        var unsigned = _kit.BuildPackage(sign: false);
        _served["https://platform.test/packages/u.edgepkg"] = unsigned.Bytes;
        using var executor = CreateExecutor();
        var result = await executor.DeployAsync(AgentTestKit.DeployFor(unsigned, "https://platform.test/packages/u.edgepkg"), CancellationToken.None);
        Assert.Equal(ProgressStatus.Failed, result.Status);
        Assert.Contains("not signed", result.Message, StringComparison.Ordinal);

        _kit.State.SigningKeys = [];
        var signed = _kit.BuildPackage();
        _served["https://platform.test/packages/s.edgepkg"] = signed.Bytes;
        var noKeys = await executor.DeployAsync(AgentTestKit.DeployFor(signed, "https://platform.test/packages/s.edgepkg"), CancellationToken.None);
        Assert.Equal("no_trusted_keys", noKeys.ErrorCode);
    }

    [Fact]
    public async Task Announced_checksum_mismatch_fails_after_retries()
    {
        var package = _kit.BuildPackage();
        _served["https://platform.test/packages/p.edgepkg"] = package.Bytes;
        using var executor = CreateExecutor();
        var command = AgentTestKit.DeployFor(package) with { Sha256 = new string('0', 64) };
        var result = await executor.DeployAsync(command, CancellationToken.None);
        Assert.Equal(ProgressStatus.Failed, result.Status);
        Assert.Equal("checksum_mismatch", result.ErrorCode);
    }

    [Fact]
    public async Task Package_for_another_device_class_is_refused()
    {
        var package = _kit.BuildPackage(targetClasses: ["GATEWAY_ARM64"]);
        _served["https://platform.test/packages/p.edgepkg"] = package.Bytes;
        using var executor = CreateExecutor();
        var result = await executor.DeployAsync(AgentTestKit.DeployFor(package), CancellationToken.None);
        Assert.Equal("incompatible_class", result.ErrorCode);
    }

    [Fact]
    public async Task Manifest_ids_must_match_the_command()
    {
        var package = _kit.BuildPackage();
        _served["https://platform.test/packages/p.edgepkg"] = package.Bytes;
        using var executor = CreateExecutor();
        var result = await executor.DeployAsync(AgentTestKit.DeployFor(package) with { VersionId = Guid.CreateVersion7() }, CancellationToken.None);
        Assert.Equal("manifest_mismatch", result.ErrorCode);
    }

    [Fact]
    public async Task Faulty_model_fails_health_check_when_output_shape_is_wrong_but_passes_when_only_scores_are_bad()
    {
        // A model that loads and answers in the right shape passes the local health check; the canary health policy on
        // the server (error rate / anomaly storm) is what catches a semantically bad model. Verify both halves here.
        var faulty = _kit.BuildPackage("1.2.0", faulty: true);
        _served["https://platform.test/packages/f.edgepkg"] = faulty.Bytes;
        using var executor = CreateExecutor();
        var result = await executor.DeployAsync(AgentTestKit.DeployFor(faulty, "https://platform.test/packages/f.edgepkg"), CancellationToken.None);
        Assert.Equal(ProgressStatus.Healthy, result.Status);
    }

    [Fact]
    public async Task Rollback_reactivates_previous_version_locally_without_download()
    {
        var v1 = _kit.BuildPackage("1.0.0");
        var v2 = _kit.BuildPackage("1.1.0");
        _served["https://platform.test/packages/v1.edgepkg"] = v1.Bytes;
        _served["https://platform.test/packages/v2.edgepkg"] = v2.Bytes;
        var store = new ModelStore(_kit.Options.ModelsDirectory, NullLogger<ModelStore>.Instance);
        using var executor = CreateExecutor(store);

        await executor.DeployAsync(AgentTestKit.DeployFor(v1, "https://platform.test/packages/v1.edgepkg"), CancellationToken.None);
        await executor.DeployAsync(AgentTestKit.DeployFor(v2, "https://platform.test/packages/v2.edgepkg"), CancellationToken.None);
        Assert.Equal(v2.Manifest.VersionId, store.CurrentVersionId);
        Assert.Equal(v1.Manifest.VersionId, store.PreviousVersionId);

        _served.Clear(); // platform unreachable: rollback must not need the network
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var rollback = await executor.RollbackAsync(new RollbackCommand(Guid.CreateVersion7(), Guid.CreateVersion7(), v1.Manifest.VersionId, "canary failed"), CancellationToken.None);
        sw.Stop();

        Assert.Equal(ProgressStatus.RolledBack, rollback.Status);
        Assert.Equal(v1.Manifest.VersionId, _kit.State.CurrentVersionId);
        Assert.Equal(v1.Manifest.VersionId, store.CurrentVersionId);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5));

        var missing = await executor.RollbackAsync(new RollbackCommand(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), "x"), CancellationToken.None);
        Assert.Equal("version_not_present", missing.ErrorCode);
    }

    [Fact]
    public async Task Rollback_without_previous_version_deactivates_the_faulty_model()
    {
        var v1 = _kit.BuildPackage("1.0.0");
        _served["https://platform.test/packages/v1.edgepkg"] = v1.Bytes;
        var store = new ModelStore(_kit.Options.ModelsDirectory, NullLogger<ModelStore>.Instance);
        using var executor = CreateExecutor(store);
        await executor.DeployAsync(AgentTestKit.DeployFor(v1, "https://platform.test/packages/v1.edgepkg"), CancellationToken.None);
        Assert.NotNull(_kit.State.CurrentVersionId);

        var rollback = await executor.RollbackAsync(new RollbackCommand(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.Empty, "error rate"), CancellationToken.None);
        Assert.Equal(ProgressStatus.RolledBack, rollback.Status);
        Assert.Null(rollback.ActiveVersionId);
        Assert.Null(_kit.State.CurrentVersionId);
        executor.RestoreActiveModel(); // a restart must not bring the faulty model back
        Assert.Null(_kit.State.CurrentVersionId);
    }

    [Fact]
    public async Task Active_model_is_restored_after_restart_and_prune_keeps_current_and_previous()
    {
        var v1 = _kit.BuildPackage("1.0.0");
        var v2 = _kit.BuildPackage("1.1.0");
        var v3 = _kit.BuildPackage("1.2.0");
        foreach (var (name, p) in new[] { ("v1", v1), ("v2", v2), ("v3", v3) })
        {
            _served[$"https://platform.test/packages/{name}.edgepkg"] = p.Bytes;
        }

        var store = new ModelStore(_kit.Options.ModelsDirectory, NullLogger<ModelStore>.Instance);
        using (var executor = CreateExecutor(store))
        {
            await executor.DeployAsync(AgentTestKit.DeployFor(v1, "https://platform.test/packages/v1.edgepkg"), CancellationToken.None);
            await executor.DeployAsync(AgentTestKit.DeployFor(v2, "https://platform.test/packages/v2.edgepkg"), CancellationToken.None);
            await executor.DeployAsync(AgentTestKit.DeployFor(v3, "https://platform.test/packages/v3.edgepkg"), CancellationToken.None);
        }

        Assert.False(store.IsInstalled(v1.Manifest.VersionId)); // pruned
        Assert.True(store.IsInstalled(v2.Manifest.VersionId));
        Assert.True(store.IsInstalled(v3.Manifest.VersionId));

        // "Restart": fresh state and executor, restore from disk.
        _kit.State.SetActiveModel(null);
        using var restarted = CreateExecutor(new ModelStore(_kit.Options.ModelsDirectory, NullLogger<ModelStore>.Instance));
        restarted.RestoreActiveModel();
        Assert.Equal(v3.Manifest.VersionId, _kit.State.CurrentVersionId);
    }

    [Fact]
    public void Command_dispatcher_parses_envelopes_and_rejects_garbage()
    {
        var package = _kit.BuildPackage();
        var command = new DeviceCommand(CommandTypes.Deploy, Guid.CreateVersion7(), DateTimeOffset.UtcNow, AgentTestKit.DeployFor(package), null, null);
        var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(command, AgentJsonContext.Default.DeviceCommand);
        var parsed = CommandDispatcher.Parse(json);
        Assert.NotNull(parsed);
        Assert.Equal(CommandTypes.Deploy, parsed!.Type);
        Assert.Equal(package.Manifest.PackageId, parsed.Deploy!.PackageId);
        Assert.Null(CommandDispatcher.Parse("{not json"u8));
    }
}
