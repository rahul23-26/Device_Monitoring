using System.Text.Json;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Enums;
using EdgeAI.Shared.Manifest;
using FluentValidation;

namespace EdgeAI.Application.Models;

public sealed record ModelDto(Guid Id, string Name, string? Description, string TaskType, ModelStatus Status, int VersionCount, string? LatestVersion, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record CreateModelRequest(string Name, string? Description, string TaskType);

public sealed record UpdateModelRequest(string? Description, ModelStatus Status);

public sealed record ModelListQuery : PagingQuery
{
    public ModelStatus? Status { get; init; }
    public string? TaskType { get; init; }
}

public sealed record TensorSpecDto(string Name, string Dtype, IReadOnlyList<int> Shape);

public sealed record PackageSummaryDto(Guid Id, string ManifestSha256, string PackageSha256, long SizeBytes, bool IsCurrent, DateTimeOffset CreatedAt);

public sealed record SignatureDto(Guid Id, string Algorithm, string KeyId, DateTimeOffset SignedAt, SignatureVerificationStatus VerificationStatus, DateTimeOffset? VerifiedAt, string? VerificationDetail);

public sealed record DeviceClassRefDto(Guid Id, string Code, string Name);

public sealed record ModelVersionDto(
    Guid Id,
    Guid ModelId,
    string ModelName,
    string Version,
    ModelFormat Format,
    ModelVersionStatus Status,
    IReadOnlyList<TensorSpecDto> Inputs,
    IReadOnlyList<TensorSpecDto> Outputs,
    bool HasBaselineStats,
    string OriginalFileName,
    long FileSizeBytes,
    string ChecksumSha256,
    string? ReleaseNotes,
    IReadOnlyList<DeviceClassRefDto> TargetDeviceClasses,
    PackageSummaryDto? CurrentPackage,
    SignatureDto? LatestSignature,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ReleasedAt);

/// <summary>Metadata sent with the multipart upload. Specs are JSON strings (form fields); the service parses and validates them.</summary>
public sealed record CreateModelVersionRequest(
    string Version,
    ModelFormat? Format,
    string InputSpec,
    string OutputSpec,
    IReadOnlyList<Guid> TargetDeviceClassIds,
    string? BaselineStats,
    string? ReleaseNotes);

public sealed record UpdateModelVersionRequest(string InputSpec, string OutputSpec, IReadOnlyList<Guid> TargetDeviceClassIds, string? BaselineStats, string? ReleaseNotes);

/// <summary>The uploaded file. The stream is read once; the original name is metadata only.</summary>
public sealed record UploadedFile(string FileName, long Length, Func<Stream> OpenRead);

public sealed record VersionIdRequest(Guid VersionId);

public sealed record VerificationResultDto(bool IsValid, Guid PackageId, string KeyId, IReadOnlyList<VerificationCheckDto> Checks, ModelVersionStatus VersionStatus);

public sealed record VerificationCheckDto(string Name, bool Passed, string Detail);

public sealed record DownloadLinkDto(Uri Url, DateTimeOffset ExpiresAt, string Sha256, long SizeBytes, Guid PackageId);

public sealed record CompatibilityDto(IReadOnlyList<DeviceClassCompatibilityDto> DeviceClasses, IReadOnlyList<GroupCompatibilityDto> Groups);

public sealed record DeviceClassCompatibilityDto(Guid Id, string Code, string Name, bool IsTargeted, bool IsCompatible, string? Reason, int DeviceCount);

public sealed record GroupCompatibilityDto(Guid Id, string Name, int DeviceCount, int CompatibleDeviceCount);

public sealed record SigningKeyDto(string KeyId, string PublicKeyPem, bool IsActive, DateTimeOffset? CreatedAt);

public static class SpecParsing
{
    private static readonly HashSet<string> Dtypes = new(StringComparer.OrdinalIgnoreCase) { "float32", "float16", "float64", "int8", "uint8", "int16", "int32", "int64", "bool", "string" };

    public static IReadOnlyList<TensorSpecDto> ParseTensorSpecs(string json, string field)
    {
        List<TensorSpecDto>? specs;
        try
        {
            specs = JsonSerializer.Deserialize<List<TensorSpecDto>>(json, JsonDefaults.Options);
        }
        catch (JsonException ex)
        {
            throw new ValidationException([new FluentValidation.Results.ValidationFailure(field, "Must be a JSON array of {name, dtype, shape[]}: " + ex.Message)]);
        }

        if (specs is null || specs.Count == 0)
        {
            throw new ValidationException([new FluentValidation.Results.ValidationFailure(field, "At least one tensor is required.")]);
        }

        foreach (var s in specs)
        {
            if (string.IsNullOrWhiteSpace(s.Name) || s.Name.Length > 128)
            {
                throw new ValidationException([new FluentValidation.Results.ValidationFailure(field, "Each tensor needs a name (max 128 chars).")]);
            }

            if (s.Dtype is null || !Dtypes.Contains(s.Dtype))
            {
                throw new ValidationException([new FluentValidation.Results.ValidationFailure(field, $"Tensor '{s.Name}' has unsupported dtype '{s.Dtype}'. Allowed: {string.Join(", ", Dtypes)}.")]);
            }

            if (s.Shape is null || s.Shape.Count == 0 || s.Shape.Any(d => d < -1 || d == 0))
            {
                throw new ValidationException([new FluentValidation.Results.ValidationFailure(field, $"Tensor '{s.Name}' needs a shape with dimensions > 0 (or -1 for dynamic).")]);
            }
        }

        if (specs.Select(s => s.Name).Distinct(StringComparer.Ordinal).Count() != specs.Count)
        {
            throw new ValidationException([new FluentValidation.Results.ValidationFailure(field, "Tensor names must be unique.")]);
        }

        return specs;
    }

    public static IReadOnlyDictionary<string, FeatureBaseline>? ParseBaseline(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        Dictionary<string, FeatureBaseline>? baseline;
        try
        {
            baseline = JsonSerializer.Deserialize<Dictionary<string, FeatureBaseline>>(json, JsonDefaults.Options);
        }
        catch (JsonException ex)
        {
            throw new ValidationException([new FluentValidation.Results.ValidationFailure("baselineStats", "Must be a JSON object of feature -> {mean, std, min, max, histogramEdges[], histogramCounts[]}: " + ex.Message)]);
        }

        if (baseline is null || baseline.Count == 0)
        {
            throw new ValidationException([new FluentValidation.Results.ValidationFailure("baselineStats", "At least one feature is required when baseline statistics are provided.")]);
        }

        foreach (var (feature, b) in baseline)
        {
            if (b.HistogramEdges is null || b.HistogramCounts is null || b.HistogramEdges.Count != b.HistogramCounts.Count + 1 || b.HistogramCounts.Count < 2)
            {
                throw new ValidationException([new FluentValidation.Results.ValidationFailure("baselineStats", $"Feature '{feature}': histogramEdges must have exactly one more entry than histogramCounts (min 2 bins).")]);
            }

            if (b.Std < 0 || b.Min > b.Max)
            {
                throw new ValidationException([new FluentValidation.Results.ValidationFailure("baselineStats", $"Feature '{feature}': std must be >= 0 and min <= max.")]);
            }
        }

        return baseline;
    }

    public static string Normalize(IReadOnlyList<TensorSpecDto> specs) => JsonSerializer.Serialize(specs, JsonDefaults.Options);

    public static string Normalize(IReadOnlyDictionary<string, FeatureBaseline> baseline) => JsonSerializer.Serialize(baseline, JsonDefaults.Options);

    public static IReadOnlyList<TensorSpecDto> ReadTensorSpecs(string json) =>
        JsonSerializer.Deserialize<List<TensorSpecDto>>(json, JsonDefaults.Options) ?? [];

    public static IReadOnlyDictionary<string, FeatureBaseline>? ReadBaseline(string? json) =>
        json is null ? null : JsonSerializer.Deserialize<Dictionary<string, FeatureBaseline>>(json, JsonDefaults.Options);
}

internal sealed class CreateModelRequestValidator : AbstractValidator<CreateModelRequest>
{
    public CreateModelRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(128).Matches("^[a-z0-9][a-z0-9-]*$").WithMessage("Name must be lower-case letters, digits and hyphens.");
        RuleFor(x => x.Description).MaximumLength(1024);
        RuleFor(x => x.TaskType).NotEmpty().MaximumLength(64);
    }
}

internal sealed class UpdateModelRequestValidator : AbstractValidator<UpdateModelRequest>
{
    public UpdateModelRequestValidator()
    {
        RuleFor(x => x.Description).MaximumLength(1024);
        RuleFor(x => x.Status).IsInEnum();
    }
}

internal sealed class CreateModelVersionRequestValidator : AbstractValidator<CreateModelVersionRequest>
{
    public const string SemVerPattern = @"^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$";

    public CreateModelVersionRequestValidator()
    {
        RuleFor(x => x.Version).NotEmpty().MaximumLength(32).Matches(SemVerPattern).WithMessage("Version must be semantic (e.g. 1.2.0 or 1.2.0-tflite).");
        RuleFor(x => x.Format).IsInEnum().When(x => x.Format.HasValue);
        RuleFor(x => x.InputSpec).NotEmpty();
        RuleFor(x => x.OutputSpec).NotEmpty();
        RuleFor(x => x.TargetDeviceClassIds).NotEmpty().WithMessage("At least one target device class is required.");
        RuleFor(x => x.ReleaseNotes).MaximumLength(2048);
    }
}

internal sealed class UpdateModelVersionRequestValidator : AbstractValidator<UpdateModelVersionRequest>
{
    public UpdateModelVersionRequestValidator()
    {
        RuleFor(x => x.InputSpec).NotEmpty();
        RuleFor(x => x.OutputSpec).NotEmpty();
        RuleFor(x => x.TargetDeviceClassIds).NotEmpty();
        RuleFor(x => x.ReleaseNotes).MaximumLength(2048);
    }
}
