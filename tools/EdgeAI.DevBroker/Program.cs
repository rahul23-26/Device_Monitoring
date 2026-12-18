using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using EdgeAI.Shared.Agent;
using MQTTnet.Protocol;
using MQTTnet.Server;

namespace EdgeAI.DevBroker;

/// <summary>
/// MQTT broker for a development machine without Docker. It applies the rules of infrastructure/docker/mosquitto:
///   devices   TLS listener, a client certificate of the device CA is required, its common name is the device code,
///             and a device may use only the topics below edge/{its code}/;
///   platform  listener on this machine only, user name and password, the other side of the same topics.
/// Production uses Mosquitto or EMQX with the access files in infrastructure/.
///
///   edgeai-devbroker --ca ca.crt --cert server.pem --key server.key.pem --platform-password-file broker.password
///                    [--device-port 8883] [--platform-port 1883] [--platform-user edgeai-api] [--bind 0.0.0.0]
/// Each option can also be given as DEVBROKER_CA, DEVBROKER_PLATFORM_PASSWORD_FILE, ...
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        string Option(string name, string? fallback = null)
        {
            var at = Array.IndexOf(args, "--" + name);
            var value = at >= 0 && at + 1 < args.Length ? args[at + 1] : Environment.GetEnvironmentVariable("DEVBROKER_" + name.Replace('-', '_').ToUpperInvariant());
            return !string.IsNullOrWhiteSpace(value) ? value : fallback ?? throw new ArgumentException($"--{name} is required.");
        }

        BrokerSettings settings;
        try
        {
            settings = new BrokerSettings(
                X509CertificateLoader.LoadCertificate(Encoding.ASCII.GetBytes(await File.ReadAllTextAsync(Option("ca")))),
                Broker.ForTls(X509Certificate2.CreateFromPemFile(Option("cert"), Option("key"))),
                (await File.ReadAllTextAsync(Option("platform-password-file"))).Trim(),
                int.Parse(Option("device-port", "8883"), System.Globalization.CultureInfo.InvariantCulture),
                int.Parse(Option("platform-port", "1883"), System.Globalization.CultureInfo.InvariantCulture),
                Option("platform-user", "edgeai-api"),
                IPAddress.Parse(Option("bind", "0.0.0.0")));
            Broker.Check(settings);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or CryptographicException or FormatException)
        {
            await Console.Error.WriteLineAsync(ex.Message);
            return 2;
        }

        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        using var broker = await Broker.StartAsync(settings, message => Console.WriteLine($"{DateTimeOffset.Now:HH:mm:ss} {message}"));
        try
        {
            await Task.Delay(Timeout.Infinite, stop.Token);
        }
        catch (OperationCanceledException)
        {
            // Ctrl+C
        }

        await broker.StopAsync();
        return 0;
    }
}

/// <param name="Ca">The device CA of the platform: only its certificates open the device listener.</param>
/// <param name="Server">The broker's own certificate, with its key.</param>
/// <param name="PlatformPassword">At least 16 characters.</param>
/// <param name="Bind">Address of the device listener. The platform listener is always this machine only.</param>
internal sealed record BrokerSettings(X509Certificate2 Ca, X509Certificate2 Server, string PlatformPassword, int DevicePort, int PlatformPort, string PlatformUser, IPAddress Bind);

internal static class Broker
{
    public const int MinimumPasswordLength = 16;
    private const string Role = "role";
    private const string Device = "device";
    private const string Platform = "platform";
    private const string Code = "code";

    public static void Check(BrokerSettings settings)
    {
        if (settings.PlatformPassword.Length < MinimumPasswordLength)
        {
            throw new ArgumentException($"The platform password must have at least {MinimumPasswordLength} characters.");
        }

        if (!settings.Server.HasPrivateKey)
        {
            throw new ArgumentException("The broker certificate has no private key.");
        }
    }

    /// <summary>Starts both listeners. The caller stops and disposes the broker.</summary>
    public static async Task<MqttServer> StartAsync(BrokerSettings settings, Action<string> log)
    {
        Check(settings);
        var password = SHA256.HashData(Encoding.UTF8.GetBytes(settings.PlatformPassword));
        var options = new MqttServerOptionsBuilder()
            .WithDefaultEndpoint().WithDefaultEndpointPort(settings.PlatformPort).WithDefaultEndpointBoundIPAddress(IPAddress.Loopback).WithDefaultEndpointBoundIPV6Address(IPAddress.None)
            .WithEncryptedEndpoint().WithEncryptedEndpointPort(settings.DevicePort).WithEncryptedEndpointBoundIPAddress(settings.Bind).WithEncryptedEndpointBoundIPV6Address(IPAddress.None)
            .WithEncryptionCertificate(settings.Server).WithEncryptionSslProtocol(SslProtocols.Tls12 | SslProtocols.Tls13)
            // The handshake asks for a certificate; whether it is one of ours is decided below, where the answer can be logged.
            .WithClientCertificate((_, _, _, _) => true)
            .Build();
        var broker = new MqttServerFactory().CreateMqttServer(options);

        broker.ValidatingConnectionAsync += e =>
        {
            if (e.IsSecureConnection)
            {
                var code = DeviceCode(e.ClientCertificate, settings.Ca);
                if (code is null)
                {
                    e.ReasonCode = MqttConnectReasonCode.NotAuthorized;
                    log($"refused {e.RemoteEndPoint}: no valid certificate of the device CA");
                    return Task.CompletedTask;
                }

                (e.SessionItems[Role], e.SessionItems[Code]) = (Device, code);
                log($"device {code} connected from {e.RemoteEndPoint}");
                return Task.CompletedTask;
            }

            if (e.UserName != settings.PlatformUser || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(e.RawPassword ?? []), password))
            {
                e.ReasonCode = MqttConnectReasonCode.BadUserNameOrPassword;
                log($"refused {e.RemoteEndPoint}: wrong user name or password");
                return Task.CompletedTask;
            }

            e.SessionItems[Role] = Platform;
            log($"platform connected as {e.ClientId}");
            return Task.CompletedTask;
        };

        broker.InterceptingPublishAsync += e =>
        {
            var topic = e.ApplicationMessage.Topic;
            var allowed = (string?)e.SessionItems[Role] == Device
                ? EdgeTopics.DeviceMayPublish((string)e.SessionItems[Code]!, topic)
                : (string?)e.SessionItems[Role] == Platform && EdgeTopics.PlatformMayPublish(topic);
            if (!allowed)
            {
                e.ProcessPublish = false;
                e.Response.ReasonCode = MqttPubAckReasonCode.NotAuthorized;
                log($"refused publish of {Who(e.SessionItems)} on {topic}");
            }

            return Task.CompletedTask;
        };

        broker.InterceptingSubscriptionAsync += e =>
        {
            var filter = e.TopicFilter.Topic;
            var allowed = (string?)e.SessionItems[Role] == Device
                ? EdgeTopics.DeviceMaySubscribe((string)e.SessionItems[Code]!, filter)
                : (string?)e.SessionItems[Role] == Platform && EdgeTopics.PlatformMaySubscribe(filter);
            if (!allowed)
            {
                e.ProcessSubscription = false;
                e.Response.ReasonCode = MqttSubscribeReasonCode.NotAuthorized;
                log($"refused subscription of {Who(e.SessionItems)} to {filter}");
            }

            return Task.CompletedTask;
        };

        broker.ClientDisconnectedAsync += e =>
        {
            log($"{e.ClientId} disconnected ({e.DisconnectType})");
            return Task.CompletedTask;
        };

        await broker.StartAsync();
        log($"devices: mqtts://{settings.Bind}:{settings.DevicePort} (certificate of '{settings.Ca.GetNameInfo(X509NameType.SimpleName, false)}' required); platform: mqtt://127.0.0.1:{settings.PlatformPort} (user {settings.PlatformUser})");
        return broker;
    }

    /// <summary>
    /// The common name of a certificate that the device CA issued and that is valid now; null otherwise.
    /// A name with a topic separator or a wildcard is never a device code: it would widen the topics of that session.
    /// </summary>
    public static string? DeviceCode(X509Certificate2? certificate, X509Certificate2 ca)
    {
        if (certificate is null)
        {
            return null;
        }

        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(ca);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck; // the platform ignores devices whose certificate it revoked
        var code = certificate.GetNameInfo(X509NameType.SimpleName, false);
        return chain.Build(certificate) && !string.IsNullOrWhiteSpace(code) && code.IndexOfAny(['/', '+', '#']) < 0 ? code : null;
    }

    /// <summary>Windows cannot use a key that exists only in memory for TLS; the PKCS#12 round trip stores it in a way it can.</summary>
    public static X509Certificate2 ForTls(X509Certificate2 withKey)
    {
        using (withKey)
        {
            return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null);
        }
    }

    private static string Who(System.Collections.IDictionary session) =>
        (string?)session[Role] == Device ? "device " + session[Code] : (string?)session[Role] ?? "unknown";
}
