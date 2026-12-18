using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Devices;
using EdgeAI.Domain.Enums;
using EdgeAI.Infrastructure.Messaging;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MQTTnet;
using MQTTnet.Formatter;
using MQTTnet.Protocol;
using MQTTnet.Server;

namespace EdgeAI.API.Tests;

/// <summary>Both ways a command reaches a device: the HTTPS mailbox and a real broker session.</summary>
[Collection(ApiCollection.Name)]
public sealed class CommandChannelTests(TestDatabase db)
{
    private static DeviceCommand Command(string type, DateTimeOffset? issuedAt = null) => new(type, Guid.NewGuid(), issuedAt ?? DateTimeOffset.UtcNow, null, null, null);

    private static InMemoryCommandPublisher Mailbox() => new(NullLogger<InMemoryCommandPublisher>.Instance, TimeProvider.System);

    [Fact]
    public async Task Mailbox_returns_commands_in_order_once_and_only_to_their_device()
    {
        var mailbox = Mailbox();
        var (device, other) = (Guid.NewGuid(), Guid.NewGuid());
        var commands = new[] { Command(CommandTypes.Deploy), Command(CommandTypes.Rollback) };
        foreach (var command in commands)
        {
            await mailbox.PublishAsync(device, command, CancellationToken.None);
        }

        Assert.Empty(await mailbox.ReceiveAsync(other, TimeSpan.Zero, CancellationToken.None));
        Assert.Equal(commands, await mailbox.ReceiveAsync(device, TimeSpan.Zero, CancellationToken.None));
        Assert.Empty(await mailbox.ReceiveAsync(device, TimeSpan.Zero, CancellationToken.None));
    }

    [Fact]
    public async Task Mailbox_drops_outdated_rollout_commands_but_keeps_configuration()
    {
        var mailbox = Mailbox();
        var device = Guid.NewGuid();
        var old = DateTimeOffset.UtcNow.AddMinutes(-10);
        await mailbox.PublishAsync(device, Command(CommandTypes.Deploy, old), CancellationToken.None);
        await mailbox.PublishAsync(device, Command(CommandTypes.Config, old), CancellationToken.None);

        Assert.Equal(CommandTypes.Config, Assert.Single(await mailbox.ReceiveAsync(device, TimeSpan.Zero, CancellationToken.None)).Type);
    }

    [Fact]
    public async Task Mailbox_wakes_a_waiting_device_immediately()
    {
        var mailbox = Mailbox();
        var device = Guid.NewGuid();
        var watch = Stopwatch.StartNew();
        var receive = mailbox.ReceiveAsync(device, TimeSpan.FromSeconds(20), CancellationToken.None);
        await mailbox.PublishAsync(device, Command(CommandTypes.Ping), CancellationToken.None);

        Assert.Single(await receive);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"took {watch.Elapsed}");
    }

    [DatabaseFact]
    public async Task Device_collects_its_configuration_over_https()
    {
        using var factory = new ApiFactory(db);
        var admin = await factory.CreateAuthenticatedClientAsync();
        using var device = await DeviceEnroller.EnrolAsync(factory, admin, SyntheticModels.GatewayX64ClassId);
        using var other = await DeviceEnroller.EnrolAsync(factory, admin, SyntheticModels.GatewayX64ClassId);
        using var agent = DeviceEnroller.DeviceClient(factory, device);
        using var otherAgent = DeviceEnroller.DeviceClient(factory, other);

        var configuration = AgentConfiguration.Default with { UploadIntervalSeconds = 45 };
        (await admin.PutAsJsonAsync($"/api/devices/{device.DeviceId}/configuration", configuration, ApiFactory.Json)).EnsureSuccessStatusCode();

        Assert.Empty((await otherAgent.GetFromJsonAsync<DeviceCommandBatch>("/api/agent/commands?wait=0", ApiFactory.Json))!.Commands);
        var command = Assert.Single((await agent.GetFromJsonAsync<DeviceCommandBatch>("/api/agent/commands?wait=5", ApiFactory.Json))!.Commands);
        Assert.Equal((CommandTypes.Config, 45), (command.Type, command.Config!.UploadIntervalSeconds));
        Assert.Equal(DeviceStatus.Online, (await DeviceAsync(admin, device.DeviceId)).Status); // asking for commands proves the device is there

        // Only a device may ask, also not an administrator.
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.GetAsync("/api/agent/commands?wait=0")).StatusCode);
    }

    [DatabaseFact]
    public async Task Broker_delivers_commands_and_reports_presence_including_the_last_will()
    {
        var port = FreePort();
        using var broker = new MqttServerFactory().CreateMqttServer(new MqttServerOptionsBuilder().WithDefaultEndpoint().WithDefaultEndpointPort(port).WithDefaultEndpointBoundIPAddress(IPAddress.Loopback).Build());
        await broker.StartAsync();
        try
        {
            using var factory = new ApiFactory(db, mqttPort: port);
            var admin = await factory.CreateAuthenticatedClientAsync();
            using var device = await DeviceEnroller.EnrolAsync(factory, admin, SyntheticModels.GatewayX64ClassId);
            var topic = EdgeTopics.DeploymentCommand(device.DeviceCode);
            var received = new ConcurrentQueue<DeviceCommand>();

            using var session = new MqttClientFactory().CreateMqttClient();
            session.ApplicationMessageReceivedAsync += e =>
            {
                received.Enqueue(JsonSerializer.Deserialize(e.ApplicationMessage.Payload.ToArray(), AgentJsonContext.Default.DeviceCommand)!);
                return Task.CompletedTask;
            };
            await session.ConnectAsync(new MqttClientOptionsBuilder().WithTcpServer("127.0.0.1", port).WithClientId("device-" + device.DeviceCode).WithProtocolVersion(MqttProtocolVersion.V500)
                .WithWillTopic(EdgeTopics.Status(device.DeviceCode)).WithWillPayload(PresencePayload(online: false)).WithWillQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).Build());
            await session.SubscribeAsync(topic, MqttQualityOfServiceLevel.AtLeastOnce);

            // Presence, retained so that it also arrives when the API subscribes later.
            await session.PublishAsync(new MqttApplicationMessageBuilder().WithTopic(EdgeTopics.Status(device.DeviceCode)).WithPayload(PresencePayload(online: true)).WithRetainFlag().WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).Build());
            await UntilAsync(async () => (await DeviceAsync(admin, device.DeviceId)).Status == DeviceStatus.Online, "device online");

            var command = Command(CommandTypes.Ping);
            await factory.Services.GetRequiredService<ICommandPublisher>().PublishAsync(device.DeviceId, command, CancellationToken.None);
            await UntilAsync(() => Task.FromResult(!received.IsEmpty), "command over the broker");
            Assert.Equal(command, Assert.Single(received));

            // Nonsense on a device topic is ignored and does not stop the messages after it.
            await session.PublishAsync(new MqttApplicationMessageBuilder().WithTopic(EdgeTopics.Status(device.DeviceCode)).WithPayload("not json").Build());
            session.Dispose(); // the connection breaks without a goodbye, as after a power cut
            await UntilAsync(async () => (await DeviceAsync(admin, device.DeviceId)).Status == DeviceStatus.Offline, "device offline after its last will");
        }
        finally
        {
            await broker.StopAsync();
        }
    }

    private static byte[] PresencePayload(bool online) => JsonSerializer.SerializeToUtf8Bytes(new Presence(online, "0.1.0-test", null, DateTimeOffset.UtcNow), AgentJsonContext.Default.Presence);

    private static async Task<DeviceDetailDto> DeviceAsync(HttpClient admin, Guid id) => (await admin.GetFromJsonAsync<DeviceDetailDto>($"/api/devices/{id}", ApiFactory.Json))!;

    private static async Task UntilAsync(Func<Task<bool>> condition, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!await condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), "Timed out waiting for " + what);
            await Task.Delay(100);
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
