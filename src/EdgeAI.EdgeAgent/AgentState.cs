using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Manifest;

namespace EdgeAI.EdgeAgent;

/// <summary>Mutable, thread-safe view of what the agent is doing; read by presence, telemetry and the deployment executor.</summary>
public sealed class AgentState
{
    private readonly object _lock = new();
    private AgentConfiguration _configuration = AgentConfiguration.Default;
    private Guid? _deviceId;
    private Guid? _currentVersionId;
    private PackageManifest? _currentManifest;
    private IReadOnlyList<TrustedKey> _signingKeys = [];

    public static string AgentVersion { get; } = typeof(AgentState).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;

    public Guid? DeviceId { get { lock (_lock) { return _deviceId; } } set { lock (_lock) { _deviceId = value; } } }

    public Guid? CurrentVersionId { get { lock (_lock) { return _currentVersionId; } } }

    public PackageManifest? CurrentManifest { get { lock (_lock) { return _currentManifest; } } }

    public AgentConfiguration Configuration
    {
        get { lock (_lock) { return _configuration; } }
        set
        {
            bool sensorsChanged;
            lock (_lock)
            {
                sensorsChanged = !_configuration.SensorSource.Equals(value.SensorSource, StringComparison.OrdinalIgnoreCase) || _configuration.SensorRateHz != value.SensorRateHz;
                _configuration = value;
            }

            if (sensorsChanged)
            {
                SensorSettingsChanged?.Invoke();
            }
        }
    }

    /// <summary>The platform chose another sensor source or rate; the inference pipeline opens the source again.</summary>
    public event Action? SensorSettingsChanged;

    public IReadOnlyList<TrustedKey> SigningKeys { get { lock (_lock) { return _signingKeys; } } set { lock (_lock) { _signingKeys = value; } } }

    /// <summary>Set when the active model changes (install or rollback); the inference pipeline reloads on the next tick.</summary>
    public event Action<PackageManifest?>? ActiveModelChanged;

    public void SetActiveModel(PackageManifest? manifest)
    {
        lock (_lock)
        {
            _currentManifest = manifest;
            _currentVersionId = manifest?.VersionId;
        }

        ActiveModelChanged?.Invoke(manifest);
    }

    public long UptimeSeconds => (long)(DateTimeOffset.UtcNow - StartedAt).TotalSeconds;
}
