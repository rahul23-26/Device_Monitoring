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
    /// <summary>Sends telemetry over the broker session; HTTPS takes over whenever the platform does not answer there. False: telemetry over HTTPS only.</summary>
    public bool MqttTelemetry { get; set; } = true;
    /// <summary>How long an upload over the broker waits for the platform's confirmation before HTTPS is used.</summary>
    public int MqttAnswerTimeoutSeconds { get; set; } = 15;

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

    /// <summary>Overrides the platform's sensorSource for this device: "system" reads the real metrics of this machine, "mqtt" the sensors on SensorMqttHost, "simulated" generates a demo signal. Empty: the platform decides.</summary>
    public string SensorSource { get; set; } = string.Empty;
    /// <summary>Broker the sensors of this site publish to, normally one on the gateway itself. Needed for the source "mqtt".</summary>
    public string SensorMqttHost { get; set; } = string.Empty;
    public int SensorMqttPort { get; set; } = 1883;
    /// <summary>Optional CSV file every sensor sample is appended to (training data for edgeai-modelforge train). Empty: no recording.</summary>
    public string SampleLogFile { get; set; } = string.Empty;

    /// <summary>Optional: trust this CA for the platform API/MQTT instead of the system store (dev profile).</summary>
    public string? CaCertificateFile { get; set; }
    /// <summary>Dev only: accept any server certificate.</summary>
    public bool DangerousAcceptAnyServerCertificate { get; set; }

    /// <summary>Attempts of a download that make no progress; an attempt that adds bytes to the partial file does not use one up.</summary>
    public int DownloadRetryCount { get; set; } = 5;
    public int DownloadTimeoutSeconds { get; set; } = 600;
    /// <summary>Size of one HTTP Range request of a package download (8 MiB). Each piece ends well before a proxy's response-time limit.</summary>
    public long DownloadChunkBytes { get; set; } = 8L * 1024 * 1024;
    /// <summary>How often the agent asks the platform which model it should run (GET /api/agent/target); at least 10 s.</summary>
    public int TargetPollSeconds { get; set; } = 60;
    /// <summary>Windows: send the errors of the event logs System and Application to the platform's Error Center.</summary>
    public bool ReportWindowsEventLog { get; set; } = true;
    /// <summary>
    /// Repairs the agent makes on its own: free its own disk space when the disk is almost full, step back when the device is
    /// overloaded, set aside a damaged buffer. Each repair is reported to the platform.
    /// </summary>
    public bool SelfHealing { get; set; } = true;
    /// <summary>The disk counts as almost full below this share of free space (and below <see cref="DiskLowMb"/>).</summary>
    public double DiskLowPercent { get; set; } = 5;
    public long DiskLowMb { get; set; } = 1024;
    /// <summary>The device counts as overloaded when CPU or memory stays at or above this for <see cref="OverloadMinutes"/> (the platform marks 95% as unhealthy).</summary>
    public double OverloadPercent { get; set; } = 95;
    public double OverloadMinutes { get; set; } = 2;

    /// <summary>Renew the device certificate when fewer than this many days remain (platform default certificates.renew_before_days = 14).</summary>
    public int CertificateRenewBeforeDays { get; set; } = 14;

    /// <summary>
    /// Automatic training: the agent keeps a reading every <see cref="TrainingReadingSeconds"/> seconds in data/training (7 days), sends
    /// them to the platform, and trains a model of this device's own readings once it has enough new ones. A model that passes its test on
    /// the newest readings and beats the one in use is sent to the platform, which signs, tests and rolls it out back to this device.
    /// </summary>
    public bool Training { get; set; } = true;
    public int TrainingReadingSeconds { get; set; } = 10;
    /// <summary>How often the agent checks whether it has enough new readings to train.</summary>
    public int TrainingCheckMinutes { get; set; } = 15;
    /// <summary>Readings needed for the first model (1,080 = 3 hours at one every 10 seconds).</summary>
    public int TrainingMinSamples { get; set; } = 1080;
    /// <summary>New readings needed before the model is trained again (8,640 = one day).</summary>
    public int TrainingRetrainSamples { get; set; } = 8640;
    /// <summary>
    /// New readings needed after a training that gave no model, because the new model failed its test or the training failed (360 = one
    /// hour). The usual reason is a device that changed shortly before: the newest readings, which test the model, are unlike the ones
    /// it learnt, and an hour later the older readings include them. Without this a new device would wait a day for its first model.
    /// </summary>
    public int TrainingRetrySamples { get; set; } = 360;
    public int TrainingKeepDays { get; set; } = 7;
    /// <summary>Share of the newest readings a model may flag in its test; above it, the model is rejected.</summary>
    public double TrainingMaxFalseAlarmRate { get; set; } = 0.02;
    /// <summary>Send the training readings to the platform (its dataset of this device, for shared models).</summary>
    public bool TrainingUploadReadings { get; set; } = true;

    public string IdentityDirectory => Path.Combine(DataDirectory, "identity");
    public string ModelsDirectory => Path.Combine(DataDirectory, "models");
    public string DownloadsDirectory => Path.Combine(DataDirectory, "downloads");
    public string BufferFile => Path.Combine(DataDirectory, "buffer.db");
    public string LogDirectory => Path.Combine(DataDirectory, "logs");
    public string TrainingDirectory => Path.Combine(DataDirectory, "training");
}
