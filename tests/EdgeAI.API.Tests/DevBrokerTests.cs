using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using EdgeAI.DevBroker;
using EdgeAI.Shared.Agent;
using MQTTnet;
using MQTTnet.Formatter;
using MQTTnet.Protocol;
using MQTTnet.Server;

namespace EdgeAI.API.Tests;

/// <summary>
/// Who may connect to the broker and which topics each side may use. The rules live in EdgeTopics; the development broker
/// applies them, and the Mosquitto access files of the deployment must say the same.
/// </summary>
public sealed class DevBrokerTests
{
    private const string Password = "a-password-for-this-test-only";

    [Theory]
    [InlineData("edge/gw-1/heartbeat", true)]
    [InlineData("edge/gw-1/telemetry", true)]
    [InlineData("edge/gw-1/inference", true)]
    [InlineData("edge/gw-1/status", true)]
    [InlineData("edge/gw-1/deployment/status", true)]
    [InlineData("edge/gw-1/deployment/command", false)] // only the platform commands
    [InlineData("edge/gw-1/sync", false)]
    [InlineData("edge/gw-2/heartbeat", false)] // another device
    [InlineData("edge/gw-1/other", false)]
    [InlineData("edge/gw-1", false)]
    [InlineData("edgeai/devices/gw-1/heartbeat", false)]
    [InlineData("$SYS/broker/clients", false)]
    public void A_device_publishes_only_its_own_reports(string topic, bool allowed) =>
        Assert.Equal(allowed, EdgeTopics.DeviceMayPublish("gw-1", topic));

    [Theory]
    [InlineData("edge/gw-1/deployment/command", true)]
    [InlineData("edge/gw-1/sync", true)]
    [InlineData("edge/gw-2/deployment/command", false)]
    [InlineData("edge/+/deployment/command", false)]
    [InlineData("edge/gw-1/#", false)]
    [InlineData("edge/#", false)]
    [InlineData("#", false)]
    [InlineData("edge/gw-1/heartbeat", false)]
    public void A_device_reads_only_what_is_addressed_to_it(string filter, bool allowed) =>
        Assert.Equal(allowed, EdgeTopics.DeviceMaySubscribe("gw-1", filter));

    [Theory]
    [InlineData("edge/gw-1/deployment/command", true, false)]
    [InlineData("edge/gw-1/sync", true, false)]
    [InlineData("edge/gw-1/heartbeat", false, false)] // the platform never speaks as a device
    [InlineData("edge/+/deployment/command", false, false)]
    [InlineData("edge/+/heartbeat", false, true)]
    [InlineData("edge/+/telemetry", false, true)]
    [InlineData("edge/+/inference", false, true)]
    [InlineData("edge/+/status", false, true)]
    [InlineData("edge/+/deployment/status", false, true)]
    [InlineData("#", false, false)]
    public void The_platform_commands_devices_and_reads_their_reports(string topic, bool publish, bool subscribe) =>
        Assert.Equal((publish, subscribe), (EdgeTopics.PlatformMayPublish(topic), EdgeTopics.PlatformMaySubscribe(topic)));

    /// <summary>Mosquitto is not started by the tests, so at least its access files must list exactly the topics of the rules above.</summary>
    [Theory]
    [InlineData("infrastructure/docker/mosquitto")]
    [InlineData("infrastructure/helm/edgeai/files")]
    public void The_Mosquitto_access_files_list_the_same_topics(string folder)
    {
        static string[] Rules(string file, string keyword) =>
            [.. File.ReadAllLines(file).Select(l => l.Trim()).Where(l => l.StartsWith(keyword + " ", StringComparison.Ordinal)).Select(l => l[(keyword.Length + 1)..]).Order(StringComparer.Ordinal)];

        var root = RepositoryRoot();
        string[] reports = [EdgeTopics.HeartbeatLevel, EdgeTopics.TelemetryLevel, EdgeTopics.InferenceLevel, EdgeTopics.StatusLevel, EdgeTopics.DeploymentStatusLevel];
        string[] answers = [EdgeTopics.DeploymentCommandLevel, EdgeTopics.SyncLevel];

        var device = Rules(Path.Combine(root, folder, "acl-devices"), "pattern");
        Assert.Equal([.. reports.Select(l => $"write edge/%u/{l}").Concat(answers.Select(l => $"read edge/%u/{l}")).Order(StringComparer.Ordinal)], device);

        var platform = Rules(Path.Combine(root, folder, "acl-platform"), "topic");
        Assert.Equal([.. reports.Select(l => $"read edge/+/{l}").Concat(answers.Select(l => $"write edge/+/{l}")).Order(StringComparer.Ordinal)], platform);
        Assert.Equal(["edgeai-api"], Rules(Path.Combine(root, folder, "acl-platform"), "user"));
    }

    [Fact]
    public async Task A_device_with_a_certificate_of_the_device_ca_reports_and_is_commanded_on_its_own_topics_only()
    {
        using var pki = new Pki();
        await using var running = await RunningBroker.StartAsync(pki);
        using var platform = await running.PlatformAsync(Password);
        using var first = await running.DeviceAsync(pki.Device("gw-1"));
        using var second = await running.DeviceAsync(pki.Device("gw-2"));

        var seen = new ConcurrentQueue<string>();
        platform.ApplicationMessageReceivedAsync += e =>
        {
            seen.Enqueue(e.ApplicationMessage.Topic);
            return Task.CompletedTask;
        };
        foreach (var filter in EdgeTopics.FromAllDevices)
        {
            Assert.Equal(MqttClientSubscribeResultCode.GrantedQoS1, await SubscribeAsync(platform, filter));
        }

        // Reports: its own topics are delivered, another device's and unknown ones are refused and do not arrive.
        Assert.Equal(MqttClientPublishReasonCode.Success, await PublishAsync(first, EdgeTopics.Heartbeat("gw-1")));
        Assert.Equal(MqttClientPublishReasonCode.Success, await PublishAsync(first, EdgeTopics.Inference("gw-1")));
        Assert.Equal(MqttClientPublishReasonCode.NotAuthorized, await PublishAsync(first, EdgeTopics.Heartbeat("gw-2")));
        Assert.Equal(MqttClientPublishReasonCode.NotAuthorized, await PublishAsync(first, EdgeTopics.DeploymentCommand("gw-2")));
        Assert.Equal(MqttClientPublishReasonCode.NotAuthorized, await PublishAsync(first, EdgeTopics.Sync("gw-1")));
        Assert.Equal(MqttClientPublishReasonCode.NotAuthorized, await PublishAsync(first, "anything/else"));
        Assert.Equal(MqttClientPublishReasonCode.Success, await PublishAsync(second, EdgeTopics.Status("gw-2")));
        await UntilAsync(() => seen.Count >= 3, "the three allowed reports");
        await Task.Delay(300);
        Assert.Equal([EdgeTopics.Heartbeat("gw-1"), EdgeTopics.Inference("gw-1"), EdgeTopics.Status("gw-2")], seen.Order(StringComparer.Ordinal));

        // Commands: a device hears its own, cannot listen to another's, and no wildcard is accepted.
        var commands = new ConcurrentQueue<string>();
        var overheard = new ConcurrentQueue<string>();
        first.ApplicationMessageReceivedAsync += e =>
        {
            commands.Enqueue(e.ApplicationMessage.Topic);
            return Task.CompletedTask;
        };
        second.ApplicationMessageReceivedAsync += e =>
        {
            overheard.Enqueue(e.ApplicationMessage.Topic);
            return Task.CompletedTask;
        };
        Assert.Equal(MqttClientSubscribeResultCode.GrantedQoS1, await SubscribeAsync(first, EdgeTopics.DeploymentCommand("gw-1")));
        Assert.Equal(MqttClientSubscribeResultCode.GrantedQoS1, await SubscribeAsync(first, EdgeTopics.Sync("gw-1")));
        Assert.Equal(MqttClientSubscribeResultCode.NotAuthorized, await SubscribeAsync(second, EdgeTopics.DeploymentCommand("gw-1")));
        Assert.Equal(MqttClientSubscribeResultCode.NotAuthorized, await SubscribeAsync(second, "edge/+/deployment/command"));
        Assert.Equal(MqttClientSubscribeResultCode.NotAuthorized, await SubscribeAsync(second, "edge/gw-1/#"));
        Assert.Equal(MqttClientSubscribeResultCode.NotAuthorized, await SubscribeAsync(second, "#"));
        Assert.Equal(MqttClientSubscribeResultCode.NotAuthorized, await SubscribeAsync(second, EdgeTopics.Heartbeat("gw-1")));

        Assert.Equal(MqttClientPublishReasonCode.Success, await PublishAsync(platform, EdgeTopics.DeploymentCommand("gw-1")));
        Assert.Equal(MqttClientPublishReasonCode.Success, await PublishAsync(platform, EdgeTopics.Sync("gw-1")));
        Assert.Equal(MqttClientPublishReasonCode.NotAuthorized, await PublishAsync(platform, EdgeTopics.Heartbeat("gw-1")));
        Assert.Equal(MqttClientSubscribeResultCode.NotAuthorized, await SubscribeAsync(platform, "#"));
        await UntilAsync(() => commands.Count >= 2, "the command and the answer for gw-1");
        await Task.Delay(300);
        Assert.Equal([EdgeTopics.DeploymentCommand("gw-1"), EdgeTopics.Sync("gw-1")], commands.Order(StringComparer.Ordinal));
        Assert.Empty(overheard);
        Assert.Contains(running.Log, l => l.Contains("refused publish of device gw-1 on edge/gw-2/heartbeat", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_a_certificate_of_the_device_ca_nobody_reaches_the_device_listener()
    {
        using var pki = new Pki();
        using var stranger = new Pki();
        await using var running = await RunningBroker.StartAsync(pki);

        await Assert.ThrowsAnyAsync<Exception>(() => running.DeviceAsync(null));
        await Assert.ThrowsAnyAsync<Exception>(() => running.DeviceAsync(stranger.Device("gw-1"))); // right name, another CA
        await Assert.ThrowsAnyAsync<Exception>(() => running.DeviceAsync(Pki.SelfSigned("gw-1")));
        await Assert.ThrowsAnyAsync<Exception>(() => running.DeviceAsync(pki.Device("gw-1", expired: true)));
        await Assert.ThrowsAnyAsync<Exception>(() => running.DeviceAsync(pki.Device("+"))); // a wildcard is not a device code
        await Assert.ThrowsAnyAsync<Exception>(() => running.DeviceAsync(pki.Device("gw-1/sync")));
        // The platform's password does not open the device listener either.
        await Assert.ThrowsAnyAsync<Exception>(() => running.DeviceAsync(null, "edgeai-api", Password));

        using var device = await running.DeviceAsync(pki.Device("gw-1"));
        Assert.True(device.IsConnected);
        Assert.Equal(7, running.Log.Count(l => l.Contains("no valid certificate of the device CA", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task The_platform_listener_asks_for_the_user_name_and_password()
    {
        using var pki = new Pki();
        await using var running = await RunningBroker.StartAsync(pki);

        await Assert.ThrowsAnyAsync<Exception>(() => running.PlatformAsync("a-wrong-password-of-some-length"));
        await Assert.ThrowsAnyAsync<Exception>(() => running.PlatformAsync(null));
        await Assert.ThrowsAnyAsync<Exception>(() => running.PlatformAsync(Password, user: "someone-else"));
        using var platform = await running.PlatformAsync(Password);
        Assert.True(platform.IsConnected);
        Assert.Equal(3, running.Log.Count(l => l.Contains("wrong user name or password", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_short_platform_password_is_not_accepted()
    {
        using var pki = new Pki();
        var settings = new BrokerSettings(pki.Ca, pki.Server, "short", 1, 2, "edgeai-api", IPAddress.Loopback);
        Assert.Contains("at least 16", Assert.Throws<ArgumentException>(() => Broker.Check(settings)).Message, StringComparison.Ordinal);
    }

    private static async Task<MqttClientPublishReasonCode> PublishAsync(IMqttClient client, string topic) =>
        (await client.PublishAsync(new MqttApplicationMessageBuilder().WithTopic(topic).WithPayload("{}").WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).Build())).ReasonCode;

    private static async Task<MqttClientSubscribeResultCode> SubscribeAsync(IMqttClient client, string filter) =>
        (await client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder().WithTopicFilter(filter, MqttQualityOfServiceLevel.AtLeastOnce).Build())).Items.Single().ResultCode;

    private static async Task UntilAsync(Func<bool> condition, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), "Timed out waiting for " + what);
            await Task.Delay(50);
        }
    }

    private static string RepositoryRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "EdgeAI.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("EdgeAI.slnx not found above the test folder.");
    }

    /// <summary>The broker on two free ports of this machine.</summary>
    private sealed class RunningBroker(MqttServer broker, int devicePort, int platformPort, ConcurrentQueue<string> log) : IAsyncDisposable
    {
        public IReadOnlyCollection<string> Log => log;

        public static async Task<RunningBroker> StartAsync(Pki pki)
        {
            var (devicePort, platformPort) = (FreePort(), FreePort());
            var log = new ConcurrentQueue<string>();
            var broker = await Broker.StartAsync(new BrokerSettings(pki.Ca, pki.Server, Password, devicePort, platformPort, "edgeai-api", IPAddress.Loopback), log.Enqueue);
            return new RunningBroker(broker, devicePort, platformPort, log);
        }

        public async Task<IMqttClient> DeviceAsync(X509Certificate2? certificate, string? user = null, string? password = null)
        {
            var options = new MqttClientOptionsBuilder().WithTcpServer("127.0.0.1", devicePort).WithClientId("device-" + Guid.NewGuid().ToString("N")).WithProtocolVersion(MqttProtocolVersion.V500)
                .WithTimeout(TimeSpan.FromSeconds(10))
                .WithTlsOptions(tls =>
                {
                    tls.UseTls();
                    tls.WithCertificateValidationHandler(_ => true); // the test's broker certificate is self-signed
                    if (certificate is not null)
                    {
                        tls.WithClientCertificates(new X509Certificate2Collection(certificate));
                    }
                });
            if (user is not null)
            {
                options = options.WithCredentials(user, password);
            }

            return await ConnectAsync(options.Build());
        }

        public Task<IMqttClient> PlatformAsync(string? password, string user = "edgeai-api")
        {
            var options = new MqttClientOptionsBuilder().WithTcpServer("127.0.0.1", platformPort).WithClientId("platform-" + Guid.NewGuid().ToString("N")).WithProtocolVersion(MqttProtocolVersion.V500)
                .WithTimeout(TimeSpan.FromSeconds(10));
            return ConnectAsync((password is null ? options : options.WithCredentials(user, password)).Build());
        }

        public async ValueTask DisposeAsync()
        {
            await broker.StopAsync();
            broker.Dispose();
        }

        private static async Task<IMqttClient> ConnectAsync(MqttClientOptions options)
        {
            var client = new MqttClientFactory().CreateMqttClient();
            try
            {
                var result = await client.ConnectAsync(options);
                if (result.ResultCode != MqttClientConnectResultCode.Success)
                {
                    throw new InvalidOperationException("The broker refused the connection: " + result.ResultCode);
                }

                return client;
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }

        private static int FreePort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
    }

    /// <summary>A device CA made for one test, the broker's certificate, and device certificates.</summary>
    private sealed class Pki : IDisposable
    {
        private readonly ECDsa _caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly List<X509Certificate2> _issued = [];

        public Pki()
        {
            var request = new CertificateRequest("CN=Test Device CA", _caKey, HashAlgorithmName.SHA256);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
            using var withKey = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(30));
            Ca = X509CertificateLoader.LoadCertificate(withKey.Export(X509ContentType.Cert));
            Server = SelfSigned("localhost");
            _issued.Add(Server);
        }

        public X509Certificate2 Ca { get; }

        public X509Certificate2 Server { get; }

        public X509Certificate2 Device(string code, bool expired = false)
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest("CN=" + code, key, HashAlgorithmName.SHA256);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.2")], false));
            var (from, to) = expired ? (DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(-1)) : (DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            using var issuer = Ca.CopyWithPrivateKey(_caKey);
            using var signed = request.Create(issuer, from, to, RandomNumberGenerator.GetBytes(12));
            var certificate = Broker.ForTls(signed.CopyWithPrivateKey(key));
            _issued.Add(certificate);
            return certificate;
        }

        public static X509Certificate2 SelfSigned(string name)
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256);
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName("localhost");
            names.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(names.Build());
            return Broker.ForTls(request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1)));
        }

        public void Dispose()
        {
            _issued.ForEach(c => c.Dispose());
            Ca.Dispose();
            _caKey.Dispose();
        }
    }
}
