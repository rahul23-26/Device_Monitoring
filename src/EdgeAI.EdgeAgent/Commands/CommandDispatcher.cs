using System.Text.Json;
using EdgeAI.EdgeAgent.Deployment;
using EdgeAI.EdgeAgent.Simulation;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Logging;

namespace EdgeAI.EdgeAgent.Commands;

/// <summary>Parses command envelopes from the commands topic and routes them. Deploy/Rollback run on the executor (serialised); Config applies immediately.</summary>
public sealed class CommandDispatcher(DeploymentExecutor executor, AgentState state, FaultInjection faults, ILogger<CommandDispatcher> logger)
{
    private readonly HashSet<Guid> _seen = [];
    private readonly Queue<Guid> _seenOrder = new();

    public event Action<AgentConfiguration>? ConfigurationApplied;

    public static DeviceCommand? Parse(ReadOnlySpan<byte> payload)
    {
        try
        {
            return JsonSerializer.Deserialize(payload, AgentJsonContext.Default.DeviceCommand);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public Task HandleAsync(ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        var command = Parse(payload.Span);
        if (command is null)
        {
            logger.LogWarning("Ignoring unparseable command ({Bytes} bytes)", payload.Length);
            return Task.CompletedTask;
        }

        return HandleAsync(command, ct);
    }

    /// <summary>A command may arrive twice (broker and HTTP, or re-sent); only the first one is executed.</summary>
    public async Task HandleAsync(DeviceCommand command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (!Remember(command.CommandId))
        {
            logger.LogInformation("Ignoring duplicate command {CommandId}", command.CommandId);
            return;
        }

        switch (command.Type)
        {
            case CommandTypes.Deploy when command.Deploy is { } deploy:
                logger.LogInformation("Deploy command {CommandId}: campaign {CampaignId}, version {VersionId}", command.CommandId, deploy.CampaignId, deploy.VersionId);
                await executor.DeployAsync(deploy, ct);
                break;
            case CommandTypes.Rollback when command.Rollback is { } rollback:
                logger.LogInformation("Rollback command {CommandId}: campaign {CampaignId}, to version {VersionId}", command.CommandId, rollback.CampaignId, rollback.ToVersionId);
                await executor.RollbackAsync(rollback, ct);
                break;
            case CommandTypes.Config when command.Config is { } config:
                state.Configuration = config;
                faults.Apply(config.Simulation);
                logger.LogInformation("Configuration applied: window {Window}s, source {Source}, threshold {Threshold}, simulation {Simulation}", config.WindowSeconds, config.SensorSource, config.AnomalyThreshold, config.Simulation);
                ConfigurationApplied?.Invoke(config);
                break;
            case CommandTypes.Ping:
                logger.LogDebug("Ping {CommandId}", command.CommandId);
                break;
            default:
                logger.LogWarning("Unknown or incomplete command type {Type} ({CommandId})", command.Type, command.CommandId);
                break;
        }
    }

    private bool Remember(Guid id)
    {
        lock (_seen)
        {
            if (!_seen.Add(id))
            {
                return false;
            }

            _seenOrder.Enqueue(id);
            while (_seenOrder.Count > 512)
            {
                _seen.Remove(_seenOrder.Dequeue());
            }

            return true;
        }
    }
}
