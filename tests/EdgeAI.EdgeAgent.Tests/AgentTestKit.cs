using System.Security.Cryptography;
using System.Text.Json;
using EdgeAI.EdgeAgent;
using EdgeAI.EdgeAgent.Commands;
using EdgeAI.EdgeAgent.Configuration;
using EdgeAI.Shared.Training;
using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Manifest;
using EdgeAI.Shared.Packaging;
using EdgeAI.Shared.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EdgeAI.EdgeAgent.Tests;

/// <summary>Builds signed packages around real ONNX models and a scratch agent environment.</summary>
public sealed class AgentTestKit : IDisposable
{
    public static readonly string[] FeatureNames = EdgeAI.EdgeAgent.Sensors.SimulatedSensorSource.FeatureNames;

    public string Root { get; } = Path.Combine(Path.GetTempPath(), "edgeai-agent-tests", Guid.NewGuid().ToString("N"));

    public ECDsa SigningKey { get; } = EcdsaP256.GenerateKey();

    public string KeyId { get; } = "test-key:v1";

    public AgentOptions Options { get; }

    public AgentState State { get; } = new();

    public AgentTestKit()
    {
        Directory.CreateDirectory(Root);
        Options = new AgentOptions { ApiBaseUrl = "https://platform.test", DeviceCode = "DEV-TEST-001", DeviceClassCode = "GATEWAY_X64", DataDirectory = Root, InferenceRuntime = "Onnx", DownloadRetryCount = 3 };
        State.DeviceId = Guid.CreateVersion7();
        State.SigningKeys = [new TrustedKey(KeyId, EcdsaP256.ExportPublicKeyPem(SigningKey))];
    }

    public IOptions<AgentOptions> OptionsWrapper => Microsoft.Extensions.Options.Options.Create(Options);

    public static NullLogger<T> Logger<T>() => NullLogger<T>.Instance;

    public sealed record BuiltPackage(byte[] Bytes, PackageManifest Manifest, string Sha256);

    /// <summary>Signed .edgepkg with a real auto-encoder; faulty = decoder gain 25 so every sample is anomalous.</summary>
    public BuiltPackage BuildPackage(string version = "1.0.0", bool faulty = false, bool sign = true, string[]? targetClasses = null, int maxLatencyMs = 2000, Guid? versionId = null)
    {
        var model = new OnnxModelBuilder { Seed = faulty ? 42 : version.GetHashCode(StringComparison.Ordinal), DecoderGain = faulty ? 25f : 1f, DecoderBias = faulty ? 3f : 0f }.Build();
        var inputs = new List<TensorSpec> { new("input", "float32", [-1, 16]) };
        var outputs = new List<TensorSpec> { new("reconstruction_error", "float32", [-1, 1]) };
        var health = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["input"] = new { dtype = "float32", shape = new[] { 1, 16 }, data = new double[16] },
        };
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["model/model.onnx"] = model,
            [PackageManifest.HealthInputFileName] = JsonSerializer.SerializeToUtf8Bytes(health),
        };
        var baseline = FeatureNames.ToDictionary(f => f, _ => new FeatureBaseline(0, 0.3, -1.5, 1.5, [-1.5, -0.75, 0, 0.75, 1.5], [10, 40, 40, 10]), StringComparer.Ordinal);
        var manifest = new PackageManifest("1.0", Guid.CreateVersion7(), Guid.CreateVersion7(), "vibration-anomaly-ae", versionId ?? Guid.CreateVersion7(), version, "ONNX",
            files.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => new ManifestFile(f.Key, Sha256Hex.Compute(f.Value), f.Value.Length)).ToList(),
            inputs, outputs, targetClasses ?? ["GATEWAY_ARM64", "GATEWAY_X64"], new RuntimeRequirements("1.17", null, 2),
            new HealthCheckSpec(PackageManifest.HealthInputFileName, [1, 1], maxLatencyMs), baseline, DateTimeOffset.UtcNow, "tests");
        var manifestBytes = ManifestSerializer.Serialize(manifest);

        using var unsigned = new MemoryStream();
        PackageWriter.Write(unsigned, manifestBytes, files);
        if (!sign)
        {
            return new BuiltPackage(unsigned.ToArray(), manifest, Sha256Hex.Compute(unsigned.ToArray()));
        }

        unsigned.Position = 0;
        var der = EcdsaP256.Sign(SigningKey, manifestBytes);
        using var signed = new MemoryStream();
        PackageWriter.AddSignature(unsigned, signed, der, new SignatureInfo(KeyId, SignatureInfo.EcdsaP256Sha256, Convert.ToBase64String(der), DateTimeOffset.UtcNow, "tests"));
        var bytes = signed.ToArray();
        return new BuiltPackage(bytes, manifest, Sha256Hex.Compute(bytes));
    }

    public static DeployCommand DeployFor(BuiltPackage package, string url = "https://platform.test/packages/p.edgepkg") =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), package.Manifest.PackageId, package.Manifest.VersionId, url, package.Sha256, package.Bytes.Length, 0);

    public void Dispose()
    {
        SigningKey.Dispose();
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // best effort
        }
        catch (UnauthorizedAccessException)
        {
            // best effort
        }
    }
}

/// <summary>Records progress reports in order.</summary>
public sealed class RecordingReporter : IProgressReporter
{
    public List<DeploymentProgress> Reports { get; } = [];

    public Task ReportAsync(DeploymentProgress progress, CancellationToken ct)
    {
        Reports.Add(progress);
        return Task.CompletedTask;
    }

    public string Last => Reports[^1].Status;
}

/// <summary>Serves package bytes (optionally failing the first N requests) in place of the platform.</summary>
public sealed class FakeHttpHandler(Func<HttpRequestMessage, int, HttpResponseMessage> responder) : HttpMessageHandler
{
    private int _calls;

    public int Calls => _calls;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var n = Interlocked.Increment(ref _calls);
        return Task.FromResult(responder(request, n));
    }
}

/// <summary>A device without a broker session: everything goes over HTTPS.</summary>
internal sealed class NoBroker : EdgeAI.EdgeAgent.Commands.ICommandChannel
{
    public bool IsConnected => false;

    public Task<bool> TryPublishProgressAsync(EdgeAI.Shared.Agent.DeploymentProgress progress, CancellationToken ct) => Task.FromResult(false);
}
