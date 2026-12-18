using EdgeAI.EdgeAgent.Commands;
using EdgeAI.EdgeAgent.Configuration;
using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Manifest;
using EdgeAI.Shared.Packaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EdgeAI.EdgeAgent.Deployment;

/// <summary>
/// Runs one deployment or rollback at a time: download -> verify (signature + hashes with pinned keys, ids and
/// device class checked against the command) -> install -> health check -> activate. Every stage is reported;
/// any failure leaves the current model running.
/// </summary>
public sealed class DeploymentExecutor(
    IOptions<AgentOptions> options,
    PackageDownloader downloader,
    ModelStore store,
    HealthChecker healthChecker,
    IProgressReporter reporter,
    AgentState state,
    ILogger<DeploymentExecutor> logger) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly AgentOptions _options = options.Value;

    /// <summary>A deployment or rollback is running; a second one would only wait behind it.</summary>
    public bool IsBusy => _gate.CurrentCount == 0;

    public async Task<DeploymentProgress> DeployAsync(DeployCommand command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        await _gate.WaitAsync(ct);
        try
        {
            if (state.CurrentVersionId == command.VersionId && store.IsInstalled(command.VersionId))
            {
                return await ReportAsync(command, ProgressStatus.Healthy, null, "Version already active.", null, ct);
            }

            await ReportAsync(command, ProgressStatus.Downloading, null, null, null, ct);
            string packagePath;
            try
            {
                packagePath = await downloader.DownloadAsync(command.PackageId, command.DownloadUrl, command.Sha256, command.SizeBytes, ct);
            }
            catch (DeploymentException ex)
            {
                return await ReportAsync(command, ProgressStatus.Failed, ex.Code, ex.Message, null, ct);
            }

            await ReportAsync(command, ProgressStatus.Verifying, null, null, null, ct);
            var verification = Verify(packagePath, command);
            if (!verification.Passed)
            {
                TryDelete(packagePath);
                return await ReportAsync(command, ProgressStatus.Failed, verification.Code, verification.Detail, null, ct);
            }

            await ReportAsync(command, ProgressStatus.Installing, null, null, null, ct);
            PackageManifest manifest;
            try
            {
                manifest = store.Install(command.VersionId, packagePath);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                TryDelete(packagePath);
                return await ReportAsync(command, ProgressStatus.Failed, "install_failed", ex.Message, null, ct);
            }

            await ReportAsync(command, ProgressStatus.Installed, null, null, null, ct);
            var health = await healthChecker.CheckAsync(store.VersionDirectory(command.VersionId), manifest, command.HealthCheckMaxLatencyMs > 0 ? command.HealthCheckMaxLatencyMs : null, ct);
            if (!health.Passed)
            {
                logger.LogWarning("Health check failed for {VersionId}: {Detail}", command.VersionId, health.Detail);
                return await ReportAsync(command, ProgressStatus.Failed, "health_check_failed", health.Detail, health.LatencyMs, ct);
            }

            var active = store.Activate(command.VersionId);
            state.SetActiveModel(active);
            TryDelete(packagePath);
            store.Prune();
            return await ReportAsync(command, ProgressStatus.Healthy, null, health.Detail, health.LatencyMs, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DeploymentProgress> RollbackAsync(RollbackCommand command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        await _gate.WaitAsync(ct);
        try
        {
            var target = command.ToVersionId;
            if (target == Guid.Empty)
            {
                // The device had no model before this campaign: stop running the faulty one.
                store.Deactivate();
                state.SetActiveModel(null);
                logger.LogInformation("Faulty model deactivated; no previous version to restore ({Reason})", command.Reason);
                var cleared = new DeploymentProgress(command.CampaignId, command.TargetId, ProgressStatus.RolledBack, null, "No previous version; faulty version deactivated.", null, null, DateTimeOffset.UtcNow);
                await reporter.ReportAsync(cleared, ct);
                return cleared;
            }

            if (!store.IsInstalled(target))
            {
                var progress = new DeploymentProgress(command.CampaignId, command.TargetId, ProgressStatus.Failed, "version_not_present", $"Rollback target {target} is not installed on this device.", null, state.CurrentVersionId, DateTimeOffset.UtcNow);
                await reporter.ReportAsync(progress, ct);
                return progress;
            }

            var manifest = store.Activate(target);
            state.SetActiveModel(manifest);
            logger.LogInformation("Rolled back to {Model} {Version} ({Reason})", manifest.ModelName, manifest.Version, command.Reason);
            var done = new DeploymentProgress(command.CampaignId, command.TargetId, ProgressStatus.RolledBack, null, command.Reason, null, target, DateTimeOffset.UtcNow);
            await reporter.ReportAsync(done, ct);
            return done;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Restores the active model from disk after a restart.</summary>
    public void RestoreActiveModel()
    {
        var current = store.CurrentVersionId;
        if (current is { } id)
        {
            var manifest = store.ReadManifest(id);
            state.SetActiveModel(manifest);
            logger.LogInformation("Restored active model {Model} {Version}", manifest?.ModelName, manifest?.Version);
        }
    }

    private (bool Passed, string? Code, string? Detail) Verify(string packagePath, DeployCommand command)
    {
        var keys = state.SigningKeys;
        if (keys.Count == 0)
        {
            return (false, "no_trusted_keys", "No signing keys are pinned on this device.");
        }

        using var stream = File.OpenRead(packagePath);
        var result = PackageVerifier.Verify(stream, keyId => keys.FirstOrDefault(k => k.KeyId == keyId)?.PublicKeyPem);
        if (!result.IsValid)
        {
            return (false, "verification_failed", result.Summary);
        }

        var manifest = result.Manifest!;
        if (manifest.PackageId != command.PackageId || manifest.VersionId != command.VersionId)
        {
            return (false, "manifest_mismatch", $"Package identifies {manifest.PackageId}/{manifest.VersionId}, command expects {command.PackageId}/{command.VersionId}.");
        }

        if (!manifest.TargetDeviceClasses.Contains(_options.DeviceClassCode, StringComparer.OrdinalIgnoreCase))
        {
            return (false, "incompatible_class", $"Package targets [{string.Join(", ", manifest.TargetDeviceClasses)}], this device is {_options.DeviceClassCode}.");
        }

        var runtime = _options.InferenceRuntime;
        if (manifest.Format.Equals("TFLITE", StringComparison.OrdinalIgnoreCase) && !runtime.Equals("Http", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "runtime_unsupported", "TFLite packages need the local inference runtime (Agent:InferenceRuntime=Http).");
        }

        return (true, null, null);
    }

    private async Task<DeploymentProgress> ReportAsync(DeployCommand command, string status, string? code, string? message, int? latencyMs, CancellationToken ct)
    {
        var progress = new DeploymentProgress(command.CampaignId, command.TargetId, status, code, message, latencyMs, state.CurrentVersionId, DateTimeOffset.UtcNow);
        await reporter.ReportAsync(progress, ct);
        return progress;
    }

    public void Dispose() => _gate.Dispose();

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // leave it; the downloads directory is pruned on the next download of the same package
        }
    }
}
