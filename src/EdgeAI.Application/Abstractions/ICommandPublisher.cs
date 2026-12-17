using EdgeAI.Shared.Agent;

namespace EdgeAI.Application.Abstractions;

/// <summary>
/// Sends a command to one device over the command channel (MQTT topic edgeai/devices/{id}/commands). The dev
/// profile without a broker uses an in-memory publisher so the API and tests still exercise the full path.
/// </summary>
public interface ICommandPublisher
{
    Task PublishAsync(Guid deviceId, DeviceCommand command, CancellationToken ct);
}
