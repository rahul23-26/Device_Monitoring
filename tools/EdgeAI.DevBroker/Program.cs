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
    private const string Role = "role";
    private const string Device = "device";
    private const string Platform = "platform";
    private const string Code = "code";

    private static async Task<int> Main(string[] args)
    {
        string Option(string name, string? fallback = null)
        {
            var at = Array.IndexOf(args, "--" + name);
            var value = at >= 0 && at + 1 < args.Length ? args[at + 1] : Environment.GetEnvironmentVariable("DEVBROKER_" + name.Replace('-', '_').ToUpperInvariant());
            return !string.IsNullOrWhiteSpace(value) ? value : fallback ?? throw new ArgumentException($"--{name} is required.");
        }

        X509Certificate2 ca, server;
        byte[] password;
        int devicePort, platformPort;
        string platformUser;
        IPAddress bind;
        try
        {
            ca = X509CertificateLoader.LoadCertificate(PemBytes(await File.ReadAllTextAsync(Option("ca"))));
            server = LoadServerCertificate(Option("cert"), Option("key"));
            password = Encoding.UTF8.GetBytes((await File.ReadAllTextAsync(Option("platform-password-file"))).Trim());
            devicePort = int.Parse(Option("device-port", "8883"), System.Globalization.CultureInfo.InvariantCulture);
            platformPort = int.Parse(Option("platform-port", "1883"), System.Globalization.CultureInfo.InvariantCulture);
            platformUser = Option("platform-user", "edgeai-api");
            bind = IPAddress.Parse(Option("bind", "0.0.0.0"));
            if (password.Length < 16)
            {
                throw new ArgumentException("The platform password must have at least 16 characters.");
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or CryptographicException or FormatException)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }

        var options = new MqttServerOptionsBuilder()
            .WithDefaultEndpoint().WithDefaultEndpointPort(platformPort).WithDefaultEndpointBoundIPAddress(IPAddress.Loopback).WithDefaultEndpointBoundIPV6Address(IPAddress.None)
            .WithEncryptedEndpoint().WithEncryptedEndpointPort(devicePort).WithEncryptedEndpointBoundIPAddress(bind).WithEncryptedEndpointBoundIPV6Address(IPAddress.None)
            .WithEncryptionCertificate(server).WithEncryptionSslProtocol(SslProtocols.Tls12 | SslProtocols.Tls13)
            // The handshake asks for a certificate; whether it is one of ours is decided below, where the answer can be logged.
            .WithClientCertificate((_, _, _, _) => true)
            .Build();
        using var broker = new MqttServerFactory().CreateMqttServer(options);

        broker.ValidatingConnectionAsync += e =>
        {
            if (e.IsSecureConnection)
            {
                var code = DeviceCode(e.ClientCertificate, ca);
                if (code is null)
                {
                    e.ReasonCode = MqttConnectReasonCode.NotAuthorized;
                    Log($"refused {e.RemoteEndPoint}: no valid certificate of the device CA");
                    return Task.CompletedTask;
                }

                (e.SessionItems[Role], e.SessionItems[Code]) = (Device, code);
                Log($"device {code} connected from {e.RemoteEndPoint}");
                return Task.CompletedTask;
            }

            var given = e.RawPassword ?? [];
            if (e.UserName != platformUser || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(given), SHA256.HashData(password)))
            {
                e.ReasonCode = MqttConnectReasonCode.BadUserNameOrPassword;
                Log($"refused {e.RemoteEndPoint}: wrong user name or password");
                return Task.CompletedTask;
            }

            e.SessionItems[Role] = Platform;
            Log($"platform connected as {e.ClientId}");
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
                Log($"refused publish of {Who(e.SessionItems)} on {topic}");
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
                Log($"refused subscription of {Who(e.SessionItems)} to {filter}");
            }

            return Task.CompletedTask;
        };

        broker.ClientDisconnectedAsync += e =>
        {
            Log($"{e.ClientId} disconnected ({e.DisconnectType})");
            return Task.CompletedTask;
        };

        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        await broker.StartAsync();
        Log($"devices: mqtts://{bind}:{devicePort} (certificate of '{ca.GetNameInfo(X509NameType.SimpleName, false)}' required); platform: mqtt://127.0.0.1:{platformPort} (user {platformUser})");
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

    /// <summary>The common name of a certificate that the device CA issued and that is valid now; null otherwise.</summary>
    internal static string? DeviceCode(X509Certificate2? certificate, X509Certificate2 ca)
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
        return chain.Build(certificate) && !string.IsNullOrWhiteSpace(code) ? code : null;
    }

    private static X509Certificate2 LoadServerCertificate(string certificateFile, string keyFile)
    {
        using var pem = X509Certificate2.CreateFromPemFile(certificateFile, keyFile);
        // Windows cannot use a key that exists only in memory for a TLS server; the PKCS#12 round trip stores it in a way it can.
        return X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), null);
    }

    private static byte[] PemBytes(string pem) => Encoding.ASCII.GetBytes(pem);

    private static string Who(System.Collections.IDictionary session) =>
        (string?)session[Role] == Device ? "device " + session[Code] : (string?)session[Role] ?? "unknown";

    private static void Log(string message) => Console.WriteLine($"{DateTimeOffset.Now:HH:mm:ss} {message}");
}
