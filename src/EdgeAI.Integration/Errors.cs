using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;

namespace EdgeAI.Integration;

public enum ErrorCategory
{
    Connection,
    Authentication,
    Timeout,
    Protocol,
    Configuration,
    DataQuality,
    Device,
    Runtime,
    Deployment,
    NotSupported,
    Unknown,
}

public enum ErrorSeverity
{
    Info,
    Warning,
    Error,
    Critical,
}

public enum ResolutionStatus
{
    Open,
    Acknowledged,
    Resolved,
}

/// <summary>
/// The one error type adapters and runtimes throw. <see cref="Code"/> is stable and documented (e.g. "modbus.illegal_data_address");
/// <see cref="OriginalError"/> keeps what the device or library said, word for word, for troubleshooting.
/// </summary>
public sealed class AdapterException : Exception
{
    public AdapterException(ErrorCategory category, string code, string message, string? originalError = null, bool transient = true, ErrorSeverity severity = ErrorSeverity.Error, Exception? inner = null)
        : base(message, inner)
    {
        Category = category;
        Code = code;
        OriginalError = originalError ?? inner?.Message ?? message;
        Transient = transient;
        Severity = severity;
    }

    public AdapterException() : this(ErrorCategory.Unknown, "adapter.unknown", "Unknown adapter error.")
    {
    }

    public AdapterException(string message) : this(ErrorCategory.Unknown, "adapter.unknown", message)
    {
    }

    public AdapterException(string message, Exception innerException) : this(ErrorCategory.Unknown, "adapter.unknown", message, inner: innerException)
    {
    }

    public ErrorCategory Category { get; }
    public string Code { get; }
    public string OriginalError { get; }
    /// <summary>True when trying again can help (a timeout); false when it cannot (wrong settings, wrong password).</summary>
    public bool Transient { get; }
    public ErrorSeverity Severity { get; }
}

/// <summary>Who and what an error or a reading belongs to. Only the fields that apply are set.</summary>
public sealed record SourceContext(
    Guid? ProjectId,
    Guid? DeviceId,
    Guid? GatewayId,
    string? DeviceCategory,
    string? DeviceType,
    Guid? ModelId = null,
    Guid? DeploymentId = null);

/// <summary>The common error structure of the platform. Every adapter and runtime error ends up in this form.</summary>
public sealed record NormalizedError(
    Guid ErrorId,
    Guid? ProjectId,
    Guid? DeviceId,
    Guid? GatewayId,
    Guid? ModelId,
    Guid? DeploymentId,
    string Component,
    ErrorCategory Category,
    ErrorSeverity Severity,
    string ErrorCode,
    string OriginalError,
    string Message,
    DateTimeOffset Timestamp,
    string CorrelationId,
    ResolutionStatus Resolution);

public static class ErrorNormalizer
{
    private const int MaxOriginalLength = 4000;

    /// <summary>Turns any failure into an <see cref="AdapterException"/>: adapter errors pass through, known library errors get a category.</summary>
    public static AdapterException Classify(Exception error, string component)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error switch
        {
            AdapterException known => known,
            AuthenticationException e => new AdapterException(ErrorCategory.Authentication, $"{component}.authentication_failed", "The device or server rejected the credentials.", e.Message, transient: false, inner: e),
            SocketException e => new AdapterException(ErrorCategory.Connection, $"{component}.socket_{e.SocketErrorCode.ToString().ToLowerInvariant()}", "The network connection to the device failed.", e.Message, inner: e),
            IOException e => new AdapterException(ErrorCategory.Connection, $"{component}.connection_lost", "The connection to the device was lost.", e.Message, inner: e),
            TimeoutException e => new AdapterException(ErrorCategory.Timeout, $"{component}.timeout", "The device did not answer in time.", e.Message, inner: e),
            OperationCanceledException e => new AdapterException(ErrorCategory.Timeout, $"{component}.timeout", "The device did not answer in time.", e.Message, inner: e),
            HttpRequestException e => new AdapterException(ErrorCategory.Connection, $"{component}.http_request_failed", "The request to the device's interface failed.", e.Message, inner: e),
            JsonException e => new AdapterException(ErrorCategory.DataQuality, $"{component}.invalid_payload", "The device sent data that is not valid JSON.", e.Message, inner: e),
            FormatException e => new AdapterException(ErrorCategory.DataQuality, $"{component}.invalid_value", "The device sent a value in an unexpected format.", e.Message, inner: e),
            NotSupportedException e => new AdapterException(ErrorCategory.NotSupported, $"{component}.not_supported", e.Message, e.Message, transient: false, inner: e),
            _ => new AdapterException(ErrorCategory.Unknown, $"{component}.unexpected", "An unexpected error occurred in the adapter.", $"{error.GetType().Name}: {error.Message}", inner: error),
        };
    }

    public static NormalizedError Normalize(Exception error, string component, SourceContext context, DateTimeOffset now, string? correlationId = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        var known = Classify(error, component);
        var original = known.OriginalError.Length > MaxOriginalLength ? known.OriginalError[..MaxOriginalLength] : known.OriginalError;
        return new NormalizedError(Guid.NewGuid(), context.ProjectId, context.DeviceId, context.GatewayId, context.ModelId, context.DeploymentId, component,
            known.Category, known.Severity, known.Code, original, known.Message, now, correlationId ?? Guid.NewGuid().ToString("N"), ResolutionStatus.Open);
    }
}
