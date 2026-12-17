using EdgeAI.Shared.Agent;

namespace EdgeAI.Application.Abstractions;

/// <summary>
/// Sends a command to one device: into its mailbox (collected over HTTPS) and, when a broker is configured, on the
/// MQTT topic edge/{device code}/deployment/command. Devices ignore the second copy.
/// </summary>
public interface ICommandPublisher
{
    Task PublishAsync(Guid deviceId, DeviceCommand command, CancellationToken ct);
}

/// <summary>Commands waiting to be collected over HTTPS.</summary>
public interface ICommandMailbox
{
    /// <summary>Returns waiting commands at once, or waits up to the given time for the first one.</summary>
    Task<IReadOnlyList<DeviceCommand>> ReceiveAsync(Guid deviceId, TimeSpan wait, CancellationToken ct);
}
