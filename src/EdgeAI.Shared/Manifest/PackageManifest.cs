using System.Text.Json;
using System.Text.Json.Serialization;

namespace EdgeAI.Shared.Manifest;

/// <summary>
/// The signed description of a model package. The exact serialized bytes (as stored in manifest.json inside the
/// package) are what the signature covers; never re-serialize before verifying.
/// </summary>
public sealed record PackageManifest(
    string SchemaVersion,
    Guid PackageId,
    Guid ModelId,
    string ModelName,
    Guid VersionId,
    string Version,
    string Format,
    IReadOnlyList<ManifestFile> Files,
    IReadOnlyList<TensorSpec> Inputs,
    IReadOnlyList<TensorSpec> Outputs,
    IReadOnlyList<string> TargetDeviceClasses,
    RuntimeRequirements Runtime,
    HealthCheckSpec HealthCheck,
    IReadOnlyDictionary<string, FeatureBaseline>? BaselineStats,
    DateTimeOffset CreatedAt,
    string CreatedBy,
    double? AnomalyThreshold = null)
{
    public const string CurrentSchemaVersion = "1.0";
    public const string ManifestFileName = "manifest.json";
    public const string SignatureFileName = "manifest.sig";
    public const string SignatureInfoFileName = "signature.json";
    public const string ModelDirectory = "model";
    public const string SamplesDirectory = "samples";
    public const string HealthInputFileName = "samples/health-input.json";
}

/// <summary>A file inside the package with its integrity data. Path uses '/' separators relative to the package root.</summary>
public sealed record ManifestFile(string Path, string Sha256, long SizeBytes);

/// <summary>Tensor description. Shape uses -1 for dynamic dimensions (batch).</summary>
public sealed record TensorSpec(string Name, string Dtype, IReadOnlyList<int> Shape);

public sealed record RuntimeRequirements(string? MinOnnxRuntime, string? MinTfliteRuntime, int Threads);

/// <summary>Post-install health check: run the sample input, expect the output shape, within the latency budget.</summary>
public sealed record HealthCheckSpec(string InputFile, IReadOnlyList<int> ExpectedOutputShape, int MaxLatencyMs);

/// <summary>Per-feature statistics of the training/baseline distribution, used for PSI drift on the server.</summary>
public sealed record FeatureBaseline(double Mean, double Std, double Min, double Max, IReadOnlyList<double> HistogramEdges, IReadOnlyList<long> HistogramCounts);

/// <summary>Sidecar written next to manifest.sig describing how the signature was produced.</summary>
public sealed record SignatureInfo(string KeyId, string Algorithm, string SignatureBase64, DateTimeOffset SignedAt, string SignedBy)
{
    public const string EcdsaP256Sha256 = "ECDSA_P256_SHA256";
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = false)]
[JsonSerializable(typeof(PackageManifest))]
[JsonSerializable(typeof(SignatureInfo))]
[JsonSerializable(typeof(JsonElement))]
public sealed partial class ManifestJsonContext : JsonSerializerContext;

public static class ManifestSerializer
{
    public static byte[] Serialize(PackageManifest manifest) => JsonSerializer.SerializeToUtf8Bytes(manifest, ManifestJsonContext.Default.PackageManifest);

    public static PackageManifest Deserialize(ReadOnlySpan<byte> utf8) =>
        JsonSerializer.Deserialize(utf8, ManifestJsonContext.Default.PackageManifest) ?? throw new JsonException("Manifest is empty.");

    public static byte[] SerializeSignatureInfo(SignatureInfo info) => JsonSerializer.SerializeToUtf8Bytes(info, ManifestJsonContext.Default.SignatureInfo);

    public static SignatureInfo DeserializeSignatureInfo(ReadOnlySpan<byte> utf8) =>
        JsonSerializer.Deserialize(utf8, ManifestJsonContext.Default.SignatureInfo) ?? throw new JsonException("Signature info is empty.");
}
