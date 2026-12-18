namespace EdgeAI.Shared.Agent;

/// <summary>
/// MQTT topics of one device: edge/{deviceId}/... The device id in a topic is the device code. It is the common name
/// of the device certificate, so the broker can limit every device to its own topics without asking the platform
/// (infrastructure/docker/mosquitto/acl-devices). Described in documentation/api/mqtt-topics.md.
/// </summary>
public static class EdgeTopics
{
    // Last levels of the topics.
    public const string DeploymentCommandLevel = "deployment/command";
    public const string SyncLevel = "sync";
    public const string HeartbeatLevel = "heartbeat";
    public const string TelemetryLevel = "telemetry";
    public const string InferenceLevel = "inference";
    public const string StatusLevel = "status";
    public const string DeploymentStatusLevel = "deployment/status";

    private const string Root = "edge/";

    // Device -> platform
    public static string Heartbeat(string deviceCode) => Topic(deviceCode, HeartbeatLevel);
    public static string Telemetry(string deviceCode) => Topic(deviceCode, TelemetryLevel);
    public static string Inference(string deviceCode) => Topic(deviceCode, InferenceLevel);
    /// <summary>Retained, and the topic of the last will.</summary>
    public static string Status(string deviceCode) => Topic(deviceCode, StatusLevel);
    public static string DeploymentStatus(string deviceCode) => Topic(deviceCode, DeploymentStatusLevel);

    // Platform -> device
    public static string DeploymentCommand(string deviceCode) => Topic(deviceCode, DeploymentCommandLevel);
    /// <summary>Answers to uploads on telemetry and inference: which items are stored and may leave the device's buffer.</summary>
    public static string Sync(string deviceCode) => Topic(deviceCode, SyncLevel);

    /// <summary>Everything devices send; the platform subscribes to these.</summary>
    public static readonly IReadOnlyList<string> FromAllDevices =
        [.. new[] { HeartbeatLevel, TelemetryLevel, InferenceLevel, StatusLevel, DeploymentStatusLevel }.Select(level => Topic("+", level))];

    /// <summary>Splits edge/{deviceCode}/{level}. False for any other topic.</summary>
    public static bool TryParse(string topic, out string deviceCode, out string level)
    {
        ArgumentNullException.ThrowIfNull(topic);
        (deviceCode, level) = (string.Empty, string.Empty);
        if (!topic.StartsWith(Root, StringComparison.Ordinal))
        {
            return false;
        }

        var rest = topic[Root.Length..];
        var slash = rest.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0 || slash == rest.Length - 1)
        {
            return false;
        }

        (deviceCode, level) = (rest[..slash], rest[(slash + 1)..]);
        return true;
    }

    // ---- Who may use which topic. The Mosquitto access files say the same; the development broker and the tests use these.

    /// <summary>A device reports only about itself.</summary>
    public static bool DeviceMayPublish(string deviceCode, string topic) =>
        TryParse(topic, out var code, out var level) && code == deviceCode && level is HeartbeatLevel or TelemetryLevel or InferenceLevel or StatusLevel or DeploymentStatusLevel;

    /// <summary>A device reads only what is addressed to it; a filter with a wildcard is never allowed.</summary>
    public static bool DeviceMaySubscribe(string deviceCode, string filter) => filter == DeploymentCommand(deviceCode) || filter == Sync(deviceCode);

    public static bool PlatformMayPublish(string topic) =>
        TryParse(topic, out var code, out var level) && !code.Contains('+', StringComparison.Ordinal) && !code.Contains('#', StringComparison.Ordinal) && level is DeploymentCommandLevel or SyncLevel;

    public static bool PlatformMaySubscribe(string filter) => FromAllDevices.Contains(filter);

    private static string Topic(string deviceCode, string level) => Root + deviceCode + "/" + level;
}
