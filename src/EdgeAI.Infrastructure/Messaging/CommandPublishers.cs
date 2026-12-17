using System.Collections.Concurrent;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading.Channels;
using EdgeAI.Application.Abstractions;
using EdgeAI.Infrastructure.Persistence;
using EdgeAI.Shared.Agent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Protocol;

namespace EdgeAI.Infrastructure.Messaging;

public sealed class MqttOptions
{
    public const string SectionName = "Mqtt";

    /// <summary>False: commands go to the in-memory publisher (dev without a broker, tests).</summary>
    public bool Enabled { get; set; }
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 8883;
    public bool Tls { get; set; } = true;
    public string ClientId { get; set; } = "edgeai-api";
    public string? Username { get; set; }
    /// <summary>From Vault; never in appsettings.</summary>
    public string? Password { get; set; }
    public string? CaCertificateFile { get; set; }
    public bool DangerousAcceptAnyServerCertificate { get; set; }
}

/// <summary>Topics use the device code: it is the common name of the device certificate, so the broker can limit each device to its own topics.</summary>
public static class MqttTopics
{
    public static string Commands(string deviceCode) => $"edgeai/devices/{deviceCode}/commands";
    public static string Status(string deviceCode) => $"edgeai/devices/{deviceCode}/status";
    public static string Deployments(string deviceCode, Guid campaignId) => $"edgeai/devices/{deviceCode}/deployments/{campaignId}";
}

/// <summary>Record of one published command, kept by the in-memory publisher for diagnostics and tests.</summary>
public sealed record PublishedCommand(Guid DeviceId, DeviceCommand Command, DateTimeOffset PublishedAt);

/// <summary>
/// One mailbox per device, collected over HTTPS. Commands are kept in memory only: the rollout re-sends unanswered
/// deploy and rollback commands, so a restart delays them but does not lose them. Also keeps the last 1000 commands for diagnostics.
/// </summary>
public sealed class InMemoryCommandPublisher(ILogger<InMemoryCommandPublisher> logger, TimeProvider clock) : ICommandPublisher, ICommandMailbox
{
    private const int Capacity = 1000;
    private const int MailboxCapacity = 50;
    /// <summary>An old deploy or rollback may no longer match the campaign; a current one has been sent again by then.</summary>
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(2);
    private readonly ConcurrentDictionary<Guid, Channel<DeviceCommand>> _mailboxes = new();
    private readonly ConcurrentQueue<PublishedCommand> _published = new();

    public IReadOnlyList<PublishedCommand> Published => _published.ToArray();

    public IEnumerable<PublishedCommand> ForDevice(Guid deviceId) => Published.Where(p => p.DeviceId == deviceId);

    public Task PublishAsync(Guid deviceId, DeviceCommand command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        _published.Enqueue(new PublishedCommand(deviceId, command, clock.GetUtcNow()));
        while (_published.Count > Capacity && _published.TryDequeue(out _))
        {
        }

        Mailbox(deviceId).Writer.TryWrite(command);
        logger.LogInformation("Command {Type} {CommandId} queued for device {DeviceId}", command.Type, command.CommandId, deviceId);
        return Task.CompletedTask;
    }

    public async Task<IReadOnlyList<DeviceCommand>> ReceiveAsync(Guid deviceId, TimeSpan wait, CancellationToken ct)
    {
        var reader = Mailbox(deviceId).Reader;
        var deadline = clock.GetUtcNow() + wait;
        while (true)
        {
            var commands = new List<DeviceCommand>();
            while (reader.TryRead(out var command))
            {
                if (command.Type == CommandTypes.Config || clock.GetUtcNow() - command.IssuedAt <= MaxAge)
                {
                    commands.Add(command);
                }
            }

            var left = deadline - clock.GetUtcNow();
            if (commands.Count > 0 || left <= TimeSpan.Zero)
            {
                return commands;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(left);
            try
            {
                await reader.WaitToReadAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return [];
            }
        }
    }

    private Channel<DeviceCommand> Mailbox(Guid deviceId) => _mailboxes.GetOrAdd(deviceId, _ =>
        Channel.CreateBounded<DeviceCommand>(new BoundedChannelOptions(MailboxCapacity) { FullMode = BoundedChannelFullMode.DropOldest }));
}

/// <summary>Mailbox first, then the broker. A broker outage is logged, not fatal: devices without a session collect over HTTPS.</summary>
public sealed class BrokerCommandPublisher(InMemoryCommandPublisher mailbox, MqttCommandPublisher broker, ILogger<BrokerCommandPublisher> logger) : ICommandPublisher
{
    public async Task PublishAsync(Guid deviceId, DeviceCommand command, CancellationToken ct)
    {
        await mailbox.PublishAsync(deviceId, command, ct);
        try
        {
            await broker.PublishAsync(deviceId, command, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Broker did not accept command {CommandId} for device {DeviceId} ({Error}); it stays available over HTTPS", command.CommandId, deviceId, ex.Message);
        }
    }
}

/// <summary>Publishes commands to the broker with QoS 1. Connects lazily and reconnects on the next publish after a drop.</summary>
public sealed class MqttCommandPublisher(IOptions<MqttOptions> options, IDbContextFactory<EdgeAiDbContext> databases, ILogger<MqttCommandPublisher> logger) : ICommandPublisher, IAsyncDisposable
{
    private readonly MqttOptions _options = options.Value;
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    /// <summary>A device keeps its code for life.</summary>
    private readonly ConcurrentDictionary<Guid, string> _codes = new();
    private IMqttClient? _client;

    public async Task PublishAsync(Guid deviceId, DeviceCommand command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!_codes.TryGetValue(deviceId, out var code))
        {
            await using var db = await databases.CreateDbContextAsync(ct);
            code = await db.Devices.Where(d => d.Id == deviceId).Select(d => d.DeviceCode).SingleAsync(ct);
            _codes[deviceId] = code;
        }

        var client = await GetClientAsync(ct);
        var payload = JsonSerializer.SerializeToUtf8Bytes(command, AgentJsonContext.Default.DeviceCommand);
        var message = new MqttApplicationMessageBuilder()
            .WithTopic(MqttTopics.Commands(code))
            .WithPayload(payload)
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .WithRetainFlag(false)
            .Build();
        await client.PublishAsync(message, ct);
        logger.LogInformation("Published command {Type} {CommandId} to device {DeviceId}", command.Type, command.CommandId, deviceId);
    }

    /// <summary>Connection settings shared with the bridge that listens to devices.</summary>
    internal static MqttClientOptions BuildOptions(MqttOptions options, string clientId)
    {
        var builder = new MqttClientOptionsBuilder().WithTcpServer(options.Host, options.Port).WithClientId(clientId).WithCleanSession();
        if (!string.IsNullOrEmpty(options.Username))
        {
            builder.WithCredentials(options.Username, options.Password);
        }

        if (options.Tls)
        {
            builder.WithTlsOptions(tls =>
            {
                tls.UseTls();
                if (options.DangerousAcceptAnyServerCertificate)
                {
                    tls.WithCertificateValidationHandler(_ => true);
                }
                else if (!string.IsNullOrEmpty(options.CaCertificateFile))
                {
                    var ca = new X509Certificate2Collection();
                    ca.ImportFromPemFile(options.CaCertificateFile);
                    tls.WithCertificateValidationHandler(args =>
                    {
                        using var chain = new X509Chain();
                        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                        chain.ChainPolicy.CustomTrustStore.AddRange(ca);
                        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                        using var leaf = new X509Certificate2(args.Certificate);
                        return chain.Build(leaf);
                    });
                }
            });
        }
        return builder.Build();
    }

    private async Task<IMqttClient> GetClientAsync(CancellationToken ct)
    {
        if (_client is { IsConnected: true })
        {
            return _client;
        }

        await _connectLock.WaitAsync(ct);
        try
        {
            if (_client is { IsConnected: true })
            {
                return _client;
            }

            _client ??= new MqttClientFactory().CreateMqttClient();
            await _client.ConnectAsync(BuildOptions(_options, _options.ClientId + "-" + Environment.MachineName), ct);
            logger.LogInformation("Connected to MQTT broker {Host}:{Port}", _options.Host, _options.Port);
            return _client;
        }
        finally
        {
            _connectLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_client is not null)
        {
            try
            {
                if (_client.IsConnected)
                {
                    await _client.DisconnectAsync();
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                logger.LogDebug(ex, "MQTT disconnect failed during dispose");
            }

            _client.Dispose();
        }

        _connectLock.Dispose();
    }
}
