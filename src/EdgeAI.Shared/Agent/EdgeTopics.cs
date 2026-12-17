namespace EdgeAI.Shared.Agent;

/// <summary>
/// MQTT topics of one device: edge/{deviceId}/... The device id in a topic is the device code. It is the common name
/// of the device certificate, so the broker can limit every device to its own topics without asking the platform
/// (infrastructure/docker/mosquitto/acl-devices). Described in documentation/api/mqtt-topics.md.
/// </summary>
public static class EdgeTopics
{
    // Last levels of the topics.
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
    public static string DeploymentCommand(string deviceCode) => Topic(deviceCode, "deployment/command");
    /// <summary>Answers to uploads on telemetry and inference: which items are stored and may leave the device's buffer.</summary>
    public static string Sync(string deviceCode) => Topic(deviceCode, "sync");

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

    private static string Topic(string deviceCode, string level) => Root + deviceCode + "/" + level;
}
