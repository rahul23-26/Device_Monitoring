using System.Collections.Concurrent;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using EdgeAI.Application.Abstractions;
using EdgeAI.Shared.Agent;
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

public static class MqttTopics
{
    public static string Commands(Guid deviceId) => $"edgeai/devices/{deviceId}/commands";
    public static string Status(Guid deviceId) => $"edgeai/devices/{deviceId}/status";
    public static string Deployments(Guid deviceId, Guid campaignId) => $"edgeai/devices/{deviceId}/deployments/{campaignId}";
}

/// <summary>Record of one published command, kept by the in-memory publisher for diagnostics and tests.</summary>
public sealed record PublishedCommand(Guid DeviceId, string Topic, DeviceCommand Command, DateTimeOffset PublishedAt);

/// <summary>No-broker publisher: logs each command and keeps the last 1000 so the dev profile and tests can observe them.</summary>
public sealed class InMemoryCommandPublisher(ILogger<InMemoryCommandPublisher> logger, TimeProvider clock) : ICommandPublisher
{
    private const int Capacity = 1000;
    private readonly ConcurrentQueue<PublishedCommand> _published = new();

    public IReadOnlyList<PublishedCommand> Published => _published.ToArray();

    public IEnumerable<PublishedCommand> ForDevice(Guid deviceId) => Published.Where(p => p.DeviceId == deviceId);

    public Task PublishAsync(Guid deviceId, DeviceCommand command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        var topic = MqttTopics.Commands(deviceId);
        _published.Enqueue(new PublishedCommand(deviceId, topic, command, clock.GetUtcNow()));
        while (_published.Count > Capacity && _published.TryDequeue(out _))
        {
        }

        logger.LogInformation("[no broker] command {Type} {CommandId} for device {DeviceId} on {Topic}", command.Type, command.CommandId, deviceId, topic);
        return Task.CompletedTask;
    }
}

/// <summary>Publishes commands to the broker with QoS 1. Connects lazily and reconnects on the next publish after a drop.</summary>
public sealed class MqttCommandPublisher(IOptions<MqttOptions> options, ILogger<MqttCommandPublisher> logger) : ICommandPublisher, IAsyncDisposable
{
    private readonly MqttOptions _options = options.Value;
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private IMqttClient? _client;

    public async Task PublishAsync(Guid deviceId, DeviceCommand command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        var client = await GetClientAsync(ct);
        var payload = JsonSerializer.SerializeToUtf8Bytes(command, AgentJsonContext.Default.DeviceCommand);
        var message = new MqttApplicationMessageBuilder()
            .WithTopic(MqttTopics.Commands(deviceId))
            .WithPayload(payload)
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .WithRetainFlag(false)
            .Build();
        await client.PublishAsync(message, ct);
        logger.LogInformation("Published command {Type} {CommandId} to device {DeviceId}", command.Type, command.CommandId, deviceId);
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
            var builder = new MqttClientOptionsBuilder()
                .WithTcpServer(_options.Host, _options.Port)
                .WithClientId(_options.ClientId + "-" + Environment.MachineName)
                .WithCleanSession();
            if (!string.IsNullOrEmpty(_options.Username))
            {
                builder.WithCredentials(_options.Username, _options.Password);
            }

            if (_options.Tls)
            {
                builder.WithTlsOptions(tls =>
                {
                    tls.UseTls();
                    if (_options.DangerousAcceptAnyServerCertificate)
                    {
                        tls.WithCertificateValidationHandler(_ => true);
                    }
                    else if (!string.IsNullOrEmpty(_options.CaCertificateFile))
                    {
                        var ca = new X509Certificate2Collection();
                        ca.ImportFromPemFile(_options.CaCertificateFile);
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

            await _client.ConnectAsync(builder.Build(), ct);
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
