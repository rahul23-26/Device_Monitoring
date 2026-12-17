namespace EdgeAI.EdgeAgent.Configuration;

/// <summary>
/// Static agent settings from agent.json / EDGEAGENT_* environment variables. Runtime behaviour (window size,
/// sensor source, thresholds) comes from the platform as <see cref="Shared.Agent.AgentConfiguration"/>.
/// </summary>
public sealed class AgentOptions
{
    public const string SectionName = "Agent";

    /// <summary>Platform API, e.g. https://api.edgeai.local. Overridden by the endpoints returned at registration.</summary>
    public string ApiBaseUrl { get; set; } = string.Empty;
    public string MqttHost { get; set; } = string.Empty;
    public int MqttPort { get; set; } = 8883;
    public bool MqttTls { get; set; } = true;

    /// <summary>Hardware/serial identifier; becomes the certificate CN and MQTT client id.</summary>
    public string DeviceCode { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    /// <summary>GATEWAY_X64 or GATEWAY_ARM64.</summary>
    public string DeviceClassCode { get; set; } = "GATEWAY_X64";
    /// <summary>One-time enrollment token (file is deleted after successful registration). Never put the token in agent.json.</summary>
    public string EnrollmentTokenFile { get; set; } = "/etc/edgeai/enrollment.token";
    public string? EnrollmentToken { get; set; }

    /// <summary>Root of the agent's state: identity/, models/, buffer.db, downloads/.</summary>
    public string DataDirectory { get; set; } = "/var/lib/edgeai";

    /// <summary>Onnx (in-process) or Http (local Python runtime, required for TFLite).</summary>
    public string InferenceRuntime { get; set; } = "Onnx";
    public string HttpRuntimeUrl { get; set; } = "http://127.0.0.1:8100";
    public int InferenceThreads { get; set; } = 2;

    /// <summary>Overrides the platform's sensorSource for this device: "system" reads the real metrics of this machine, "simulated" the demo signal. Empty: the platform decides.</summary>
    public string SensorSource { get; set; } = string.Empty;
    /// <summary>Optional CSV file every sensor sample is appended to (training data for edgeai-modelforge train). Empty: no recording.</summary>
    public string SampleLogFile { get; set; } = string.Empty;

    /// <summary>Optional: trust this CA for the platform API/MQTT instead of the system store (dev profile).</summary>
    public string? CaCertificateFile { get; set; }
    /// <summary>Dev only: accept any server certificate.</summary>
    public bool DangerousAcceptAnyServerCertificate { get; set; }

    public int DownloadRetryCount { get; set; } = 5;
    public int DownloadTimeoutSeconds { get; set; } = 600;
    /// <summary>Renew the device certificate when fewer than this many days remain (platform default certificates.renew_before_days = 14).</summary>
    public int CertificateRenewBeforeDays { get; set; } = 14;

    public string IdentityDirectory => Path.Combine(DataDirectory, "identity");
    public string ModelsDirectory => Path.Combine(DataDirectory, "models");
    public string DownloadsDirectory => Path.Combine(DataDirectory, "downloads");
    public string BufferFile => Path.Combine(DataDirectory, "buffer.db");
}
