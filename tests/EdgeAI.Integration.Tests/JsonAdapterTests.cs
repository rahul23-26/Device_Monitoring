using System.Net;
using System.Net.Sockets;
using System.Text;
using EdgeAI.Integration.Adapters;
using MQTTnet;
using MQTTnet.Server;

namespace EdgeAI.Integration.Tests;

public class HttpJsonAdapterTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private const string Settings = """
        { "url": "https://pos.example.test/api/terminal/17/status", "auth": "bearer", "secret": "pos-token", "points": [
          { "metric": "transactions_pending", "path": "sync.pending" },
          { "metric": "app_version", "path": "app.version", "dataType": "text" },
          { "metric": "printer_ok", "path": "devices[0].ok", "dataType": "boolean" },
          { "metric": "paper_level", "path": "devices[0].paper", "scale": 100, "unit": "%" } ] }
        """;

    [Fact]
    public async Task Takes_the_configured_fields_and_leaves_missing_ones_without_a_value()
    {
        using var handler = new Handler(_ => Json("""{ "sync": { "pending": 4 }, "app": { "version": "3.2.0" }, "devices": [ { "ok": true } ] }"""));
        var adapter = new HttpJsonAdapter(handler);
        var config = AdapterConfiguration.Parse(Settings, new Dictionary<string, string> { ["pos-token"] = "t0ken" });

        await using var connection = await adapter.ConnectAsync(config, CancellationToken.None);
        var result = await connection.ReadAsync(CancellationToken.None);

        Assert.Equal(4, result.Readings[0].Value.Number);
        Assert.Equal("3.2.0", result.Readings[1].Value.Text);
        Assert.True(result.Readings[2].Value.Flag);
        Assert.Equal(ReadingQuality.Bad, result.Readings[3].Quality);
        Assert.False(result.Readings[3].Value.HasValue);
        Assert.False(result.OriginalPayload.IsEmpty);
        Assert.Equal("Bearer", handler.Requests[0].Headers.Authorization!.Scheme);
        Assert.Equal("t0ken", handler.Requests[0].Headers.Authorization!.Parameter);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Rejected_credentials_are_an_authentication_error_that_is_not_retried()
    {
        using var handler = new Handler(_ => Json("{}", HttpStatusCode.Unauthorized));
        var config = AdapterConfiguration.Parse(Settings, new Dictionary<string, string> { ["pos-token"] = "wrong" });

        var error = await Assert.ThrowsAsync<AdapterException>(() => new HttpJsonAdapter(handler).ConnectAsync(config, CancellationToken.None));

        Assert.Equal(ErrorCategory.Authentication, error.Category);
        Assert.False(error.Transient);
    }

    [Fact]
    public async Task A_server_failure_can_be_retried_and_an_answer_that_is_not_json_is_a_data_error()
    {
        using var failing = new Handler(_ => Json("{}", HttpStatusCode.ServiceUnavailable));
        var config = AdapterConfiguration.Parse(Settings, new Dictionary<string, string> { ["pos-token"] = "t" });
        var down = await Assert.ThrowsAsync<AdapterException>(() => new HttpJsonAdapter(failing).ConnectAsync(config, CancellationToken.None));
        Assert.Equal("http.status_503", down.Code);
        Assert.True(down.Transient);

        using var html = new Handler(_ => Json("<html>login</html>"));
        var wrong = await Assert.ThrowsAsync<AdapterException>(() => new HttpJsonAdapter(html).ConnectAsync(config, CancellationToken.None));
        Assert.Equal(ErrorCategory.DataQuality, wrong.Category);
    }

    [Fact]
    public async Task A_secret_is_named_in_the_settings_never_written_into_them()
    {
        var adapter = new HttpJsonAdapter();
        var inUrl = AdapterConfiguration.Parse("""{ "url": "https://user:pass@host.test/x", "points": [{ "metric": "a", "path": "a" }] }""");
        Assert.Contains(adapter.Validate(inUrl).Problems, p => p.Field == "url");

        var noSecret = AdapterConfiguration.Parse("""{ "url": "https://host.test/x", "auth": "bearer", "points": [{ "metric": "a", "path": "a..b" }] }""");
        var fields = adapter.Validate(noSecret).Problems.Select(p => p.Field).ToList();
        Assert.Contains("secret", fields);
        Assert.Contains("points[0].path", fields);

        var notSupplied = AdapterConfiguration.Parse(Settings);
        var error = await Assert.ThrowsAsync<AdapterException>(() => adapter.ConnectAsync(notSupplied, CancellationToken.None));
        Assert.Equal(ErrorCategory.Configuration, error.Category);
    }
}

public class MqttJsonAdapterTests
{
    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string Settings(int port) => $$"""
        { "host": "127.0.0.1", "port": {{port}}, "topics": [
          { "topic": "plant/+/env", "points": [ { "metric": "temperature", "path": "t", "unit": "C", "timestampPath": "ts" }, { "metric": "humidity", "path": "h" } ] } ] }
        """;

    [Fact]
    public async Task Messages_published_by_a_device_become_readings()
    {
        var port = FreePort();
        using var broker = new MqttServerFactory().CreateMqttServer(new MqttServerOptionsBuilder().WithDefaultEndpoint().WithDefaultEndpointPort(port).Build());
        await broker.StartAsync();
        var adapter = new MqttJsonAdapter();
        var config = AdapterConfiguration.Parse(Settings(port));
        Assert.True(adapter.Validate(config).IsValid);

        await using var connection = await adapter.ConnectAsync(config, CancellationToken.None);
        using var device = new MqttClientFactory().CreateMqttClient();
        await device.ConnectAsync(new MqttClientOptionsBuilder().WithTcpServer("127.0.0.1", port).Build());
        await device.PublishStringAsync("plant/line-1/env", """{ "t": 21.5, "h": "48", "ts": "2026-12-17T10:00:00Z" }""");
        await device.PublishStringAsync("plant/line-1/env", "not json");
        await device.PublishStringAsync("plant/line-1/other", """{ "t": 99 }""");

        var readings = new List<SourceReading>();
        for (var i = 0; i < 50 && readings.Count < 2; i++)
        {
            readings.AddRange((await connection.ReadAsync(CancellationToken.None)).Readings);
            await Task.Delay(100);
        }

        Assert.Equal(2, readings.Count);
        Assert.Equal(21.5, readings[0].Value.Number);
        Assert.Equal(new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero), readings[0].Timestamp);
        Assert.Equal(48, readings[1].Value.Number);
        var diagnostics = await connection.DiagnoseAsync(CancellationToken.None);
        Assert.Equal("1", diagnostics.Details["messagesNotJson"]);
        await broker.StopAsync();
    }

    [Fact]
    public async Task A_broker_that_is_not_there_is_a_connection_error()
    {
        var config = AdapterConfiguration.Parse(Settings(FreePort()));
        var error = await Assert.ThrowsAsync<AdapterException>(() => new MqttJsonAdapter().ConnectAsync(config, CancellationToken.None));
        Assert.Equal(ErrorCategory.Connection, error.Category);
    }

    [Theory]
    [InlineData("a/b", true)]
    [InlineData("a/+/c", true)]
    [InlineData("a/#", true)]
    [InlineData("a/#/c", false)]
    [InlineData("a/b+", false)]
    [InlineData("", false)]
    public void Topic_filters_are_checked(string filter, bool valid) => Assert.Equal(valid, MqttJsonAdapter.IsValidFilter(filter));
}
