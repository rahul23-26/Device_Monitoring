using System.Buffers;
using System.Globalization;
using System.Text.Json;
using MQTTnet;
using MQTTnet.Protocol;

namespace EdgeAI.Integration.Adapters;

public sealed record MqttTopic(string Filter, IReadOnlyList<JsonPoint> Points);

public sealed record MqttJsonSettings(string Host, int Port, bool Tls, string? ClientId, string? UserName, string? SecretName, IReadOnlyList<MqttTopic> Topics)
{
    public static MqttJsonSettings Read(SettingsReader reader, IReadOnlyDictionary<string, string> secrets, bool checkSecrets)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var tls = reader.Flag("tls", false);
        var user = reader.OptionalText("userName");
        var secret = reader.SecretName("secret", secrets, checkSecrets);
        if (user is not null && secret is null)
        {
            reader.Problem("secret", "is required when a user name is set.");
        }

        var topics = reader.List("topics", t =>
        {
            var filter = t.Text("topic", maxLength: 512);
            if (filter.Length > 0 && !MqttJsonAdapter.IsValidFilter(filter))
            {
                t.Problem("topic", "is not a valid MQTT topic filter.");
            }

            return new MqttTopic(filter, t.List("points", JsonPoint.Read));
        }, maxItems: 100);
        return new MqttJsonSettings(reader.Text("host", maxLength: 253), reader.Integer("port", 1, 65535, tls ? 8883 : 1883), tls, reader.OptionalText("clientId"), user, secret, topics);
    }
}

/// <summary>
/// Subscribes to topics of an MQTT broker on which devices publish JSON, and takes the configured fields as metrics.
/// The device pushes; a read hands over what arrived since the last one. Messages that are not JSON are counted, not guessed at.
/// </summary>
public sealed class MqttJsonAdapter(TimeProvider? time = null) : IDeviceAdapter
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public AdapterDescriptor Descriptor { get; } = new("mqtt-json", "MQTT (JSON)", "MQTT", AdapterFamily.IotProtocol, IntegrationMode.ProtocolConnectedDevice,
        SupportsDiscovery: false, SupportsIdentification: false, "1.0",
        "Subscribes to MQTT topics that carry JSON messages (sensors, IoT gateways, trackers). MQTT 5 and 3.1.1, optional TLS, user name and password.");

    public static bool IsValidFilter(string filter)
    {
        var levels = filter.Split('/');
        for (var i = 0; i < levels.Length; i++)
        {
            var level = levels[i];
            if ((level.Contains('#', StringComparison.Ordinal) && (level != "#" || i != levels.Length - 1)) || (level.Contains('+', StringComparison.Ordinal) && level != "+"))
            {
                return false;
            }
        }

        return filter.Length > 0;
    }

    public ConfigurationValidation Validate(AdapterConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var reader = new SettingsReader(configuration.Settings);
        MqttJsonSettings.Read(reader, configuration.Secrets, checkSecrets: false);
        return reader.Result;
    }

    public Task<IReadOnlyList<DiscoveredDevice>> DiscoverAsync(AdapterConfiguration scope, CancellationToken ct) =>
        throw new AdapterException(ErrorCategory.NotSupported, "mqtt.discovery_not_supported", "Devices behind an MQTT broker are not discovered. Enter the topics they publish on.", transient: false, severity: ErrorSeverity.Info);

    public async Task<IDeviceConnection> ConnectAsync(AdapterConfiguration configuration, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var reader = new SettingsReader(configuration.Settings);
        var settings = MqttJsonSettings.Read(reader, configuration.Secrets, checkSecrets: true);
        if (!reader.Result.IsValid)
        {
            throw new AdapterException(ErrorCategory.Configuration, "mqtt.invalid_configuration", "The adapter settings of this device are not valid.",
                string.Join("; ", reader.Problems.Select(p => $"{p.Field}: {p.Message}")), transient: false);
        }

        var connection = new MqttJsonConnection(settings, _time);
        try
        {
            await connection.OpenAsync(settings.SecretName is null ? null : configuration.Secrets[settings.SecretName], ct);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>The readings of one message for the topic filters that match its topic.</summary>
    internal static IReadOnlyList<SourceReading> Extract(MqttJsonSettings settings, string topic, JsonElement payload, DateTimeOffset receivedAt) =>
        [.. settings.Topics.Where(t => MqttTopicFilterComparer.Compare(topic, t.Filter) == MqttTopicFilterCompareResult.IsMatch).SelectMany(t => t.Points).Select(p => p.Extract(payload, receivedAt))];
}

internal sealed class MqttJsonConnection(MqttJsonSettings settings, TimeProvider time) : IDeviceConnection
{
    private const int MaxBuffered = 2000;
    private readonly IMqttClient _client = new MqttClientFactory().CreateMqttClient();
    private readonly Lock _gate = new();
    private readonly Queue<(string Topic, byte[] Payload, DateTimeOffset At)> _received = new();
    private long _dropped;
    private long _notJson;
    private long _messages;
    private DateTimeOffset? _lastMessage;
    private string? _lost;

    public ConnectionState State => _client.IsConnected ? ConnectionState.Connected : _lost is null ? ConnectionState.Disconnected : ConnectionState.Faulted;

    public async Task OpenAsync(string? password, CancellationToken ct)
    {
        _client.ApplicationMessageReceivedAsync += e =>
        {
            lock (_gate)
            {
                if (_received.Count >= MaxBuffered)
                {
                    _received.Dequeue();
                    _dropped++;
                }

                _received.Enqueue((e.ApplicationMessage.Topic, e.ApplicationMessage.Payload.ToArray(), time.GetUtcNow()));
                _messages++;
                _lastMessage = time.GetUtcNow();
            }

            return Task.CompletedTask;
        };
        _client.DisconnectedAsync += e =>
        {
            _lost = e.Exception?.Message ?? e.ReasonString ?? e.Reason.ToString();
            return Task.CompletedTask;
        };

        var builder = new MqttClientOptionsBuilder()
            .WithTcpServer(settings.Host, settings.Port)
            .WithClientId(settings.ClientId ?? $"edgeai-adapter-{Guid.NewGuid():N}")
            .WithCleanSession()
            .WithKeepAlivePeriod(TimeSpan.FromSeconds(30));
        if (settings.UserName is not null)
        {
            builder = builder.WithCredentials(settings.UserName, password);
        }

        if (settings.Tls)
        {
            builder = builder.WithTlsOptions(tls => tls.UseTls());
        }

        try
        {
            var result = await _client.ConnectAsync(builder.Build(), ct);
            if (result.ResultCode != MqttClientConnectResultCode.Success)
            {
                var credentials = result.ResultCode is MqttClientConnectResultCode.BadUserNameOrPassword or MqttClientConnectResultCode.NotAuthorized;
                throw new AdapterException(credentials ? ErrorCategory.Authentication : ErrorCategory.Connection, $"mqtt.connect_{result.ResultCode.ToString().ToLowerInvariant()}",
                    credentials ? "The broker rejected the credentials." : "The broker refused the connection.", result.ReasonString ?? result.ResultCode.ToString(), transient: !credentials);
            }

            var subscribe = new MqttClientSubscribeOptionsBuilder();
            foreach (var topic in settings.Topics)
            {
                subscribe = subscribe.WithTopicFilter(topic.Filter, MqttQualityOfServiceLevel.AtLeastOnce);
            }

            await _client.SubscribeAsync(subscribe.Build(), ct);
        }
        catch (Exception ex) when (ex is not AdapterException and not OperationCanceledException)
        {
            throw new AdapterException(ErrorCategory.Connection, "mqtt.connect_failed", $"No connection to the broker {settings.Host}:{settings.Port.ToString(CultureInfo.InvariantCulture)}.", ex.Message, inner: ex);
        }
    }

    public Task<DeviceIdentity> IdentifyAsync(CancellationToken ct) => Task.FromResult(DeviceIdentity.Unknown);

    public Task<ReadResult> ReadAsync(CancellationToken ct)
    {
        if (!_client.IsConnected)
        {
            throw new AdapterException(ErrorCategory.Connection, "mqtt.session_lost", "The session with the broker was lost.", _lost ?? "disconnected");
        }

        List<(string Topic, byte[] Payload, DateTimeOffset At)> batch;
        lock (_gate)
        {
            batch = [.. _received];
            _received.Clear();
        }

        var readings = new List<SourceReading>();
        byte[]? single = null;
        foreach (var (topic, payload, at) in batch)
        {
            try
            {
                using var document = JsonDocument.Parse(payload);
                readings.AddRange(MqttJsonAdapter.Extract(settings, topic, document.RootElement, at));
                single = batch.Count == 1 ? payload : null;
            }
            catch (JsonException)
            {
                _notJson++;
            }
        }

        // The unchanged payload is handed over only when the readings come from exactly one message; several messages have no single original.
        return Task.FromResult(new ReadResult(readings, single ?? default(ReadOnlyMemory<byte>), single is null ? null : "application/json"));
    }

    public Task<ConnectionDiagnostics> DiagnoseAsync(CancellationToken ct)
    {
        var details = new Dictionary<string, string>
        {
            ["broker"] = $"{settings.Host}:{settings.Port.ToString(CultureInfo.InvariantCulture)}",
            ["tls"] = settings.Tls ? "true" : "false",
            ["messagesReceived"] = _messages.ToString(CultureInfo.InvariantCulture),
            ["messagesNotJson"] = _notJson.ToString(CultureInfo.InvariantCulture),
            ["messagesDropped"] = _dropped.ToString(CultureInfo.InvariantCulture),
        };
        if (_lastMessage is { } last)
        {
            details["lastMessage"] = last.ToString("O", CultureInfo.InvariantCulture);
        }

        if (_lost is not null && !_client.IsConnected)
        {
            details["sessionLost"] = _lost;
        }

        return Task.FromResult(new ConnectionDiagnostics(State, details));
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_client.IsConnected)
            {
                await _client.DisconnectAsync();
            }
        }
        catch (Exception)
        {
            // Closing a broken session may fail; the client is disposed either way.
        }

        _client.Dispose();
    }
}
