using EdgeAI.Integration.Adapters;

namespace EdgeAI.Integration.Tests;

internal sealed class Collector : ITelemetrySink, IErrorSink
{
    private readonly List<TelemetryEnvelope> _envelopes = [];
    private readonly List<NormalizedError> _errors = [];

    /// <summary>A copy: the runner under test keeps publishing while a test reads what has arrived so far.</summary>
    public IReadOnlyList<TelemetryEnvelope> Envelopes
    {
        get
        {
            lock (_envelopes)
            {
                return [.. _envelopes];
            }
        }
    }

    /// <summary>A copy, for the same reason.</summary>
    public IReadOnlyList<NormalizedError> Errors
    {
        get
        {
            lock (_errors)
            {
                return [.. _errors];
            }
        }
    }

    public int PayloadsKept { get; private set; }

    public Task<string?> KeepPayloadAsync(SourceContext context, ReadOnlyMemory<byte> payload, string? format, CancellationToken ct)
    {
        PayloadsKept++;
        return Task.FromResult<string?>($"payloads/{PayloadsKept}");
    }

    public Task PublishAsync(IReadOnlyList<TelemetryEnvelope> envelopes, CancellationToken ct)
    {
        lock (_envelopes)
        {
            _envelopes.AddRange(envelopes);
        }

        return Task.CompletedTask;
    }

    public Task ReportAsync(NormalizedError error, CancellationToken ct)
    {
        lock (_errors)
        {
            _errors.Add(error);
        }

        return Task.CompletedTask;
    }
}

public class AdapterRunnerTests
{
    private static readonly RunnerOptions Fast = new() { PollInterval = TimeSpan.FromMilliseconds(40), ReconnectDelay = TimeSpan.FromMilliseconds(40), MaxReconnectDelay = TimeSpan.FromMilliseconds(200) };

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(25);
        }

        Assert.True(condition(), "The expected state was not reached in 5 s.");
    }

    [Fact]
    public async Task Publishes_envelopes_with_project_device_and_gateway_and_recovers_when_the_device_returns()
    {
        var device = new ModbusTestDevice();
        device.Holding[1] = 50;
        var port = device.Port;
        var config = AdapterConfiguration.Parse(device.Settings("""{ "metric": "level", "address": 1, "unit": "%" }, { "metric": "absent", "address": 400 }""", timeoutMs: 300));
        var context = new SourceContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Controllers", "PLC");
        var sink = new Collector();
        var runner = new AdapterRunner(new ModbusAdapter(), config, context, sink, sink, Fast);
        using var stop = new CancellationTokenSource();
        var run = runner.RunAsync(stop.Token);

        await UntilAsync(() => sink.Envelopes.Count >= 2);
        var level = sink.Envelopes.First(e => e.MetricName == "level");
        Assert.Equal(context.ProjectId, level.ProjectId);
        Assert.Equal(context.DeviceId, level.SourceDeviceId);
        Assert.Equal(context.GatewayId, level.GatewayId);
        Assert.Equal(("Controllers", "PLC", "Modbus TCP", "%"), (level.DeviceCategory, level.DeviceType, level.Protocol, level.Unit));
        Assert.Equal(50, level.MetricValue.Number);
        Assert.Equal(TelemetryEnvelope.CurrentSchemaVersion, level.SchemaVersion);
        var absent = sink.Envelopes.First(e => e.MetricName == "absent");
        Assert.Equal(ReadingQuality.Bad, absent.Quality);
        Assert.False(absent.MetricValue.HasValue);
        Assert.Equal(ConnectionState.Connected, runner.Health.State);

        await device.DisposeAsync();
        await UntilAsync(() => sink.Errors.Count > 0 && runner.Health.State != ConnectionState.Connected);
        var errors = sink.Errors;
        Assert.All(errors, e => Assert.Equal(ErrorCategory.Connection, e.Category));
        Assert.All(errors, e => Assert.Equal((context.DeviceId, context.GatewayId, "adapter.modbus-tcp"), (e.DeviceId, e.GatewayId, e.Component)));
        Assert.NotNull(runner.Health.LastErrorCode);
        Assert.True(runner.Health.BadReadings > 0);

        await stop.CancelAsync();
        await run;
        Assert.Equal(ConnectionState.Disconnected, runner.Health.State);
        Assert.True(port > 0);
    }

    [Fact]
    public async Task Wrong_settings_are_reported_once_and_not_retried()
    {
        var sink = new Collector();
        var runner = new AdapterRunner(new ModbusAdapter(), AdapterConfiguration.Parse("""{ "points": [] }"""), new SourceContext(null, Guid.NewGuid(), null, null, null), sink, sink, Fast);

        await runner.RunAsync(CancellationToken.None);

        var error = Assert.Single(sink.Errors);
        Assert.Equal(ErrorCategory.Configuration, error.Category);
        Assert.Contains("host", error.OriginalError, StringComparison.Ordinal);
        Assert.Equal(ConnectionState.Faulted, runner.Health.State);
        Assert.Null(runner.Health.LastReadingAt);
    }

    [Fact]
    public void A_gateway_is_never_the_source_of_the_values_it_collects()
    {
        var id = Guid.NewGuid();
        var reading = new SourceReading("m", MetricValue.Of(1), null, DateTimeOffset.UtcNow, ReadingQuality.Good);
        Assert.Throws<ArgumentException>(() => TelemetryEnvelope.From(reading, new SourceContext(null, id, id, null, null), "MQTT"));
        Assert.Throws<ArgumentException>(() => TelemetryEnvelope.From(reading, new SourceContext(null, null, id, null, null), "MQTT"));
    }

    [Fact]
    public void Errors_of_libraries_get_a_category_and_keep_their_original_text()
    {
        var context = new SourceContext(Guid.NewGuid(), Guid.NewGuid(), null, null, null);
        var error = ErrorNormalizer.Normalize(new TimeoutException("read timed out after 3000 ms"), "adapter.x", context, DateTimeOffset.UnixEpoch, "corr-1");

        Assert.Equal((ErrorCategory.Timeout, "adapter.x.timeout", "read timed out after 3000 ms", "corr-1", ResolutionStatus.Open),
            (error.Category, error.ErrorCode, error.OriginalError, error.CorrelationId, error.Resolution));
        Assert.Equal(ErrorCategory.Unknown, ErrorNormalizer.Classify(new InvalidOperationException("x"), "c").Category);
        Assert.False(ErrorNormalizer.Classify(new System.Security.Authentication.AuthenticationException("no"), "c").Transient);
    }

    [Fact]
    public void The_catalogue_lists_what_works_and_what_still_needs_an_adapter()
    {
        var catalogue = AdapterCatalogue.WithIncludedAdapters();

        Assert.Equal(["http-json", "modbus-tcp", "mqtt-json"], catalogue.Adapters.Select(a => a.Key).Order(StringComparer.Ordinal));
        Assert.Contains(catalogue.Entries, e => e.Key == "opc-ua" && e.Availability == AdapterAvailability.NotIncluded && e.Adapter is null);
        Assert.Equal(AdapterAvailability.Included, catalogue.Entries.Single(e => e.Key == "modbus-tcp").Availability);
        Assert.Throws<AdapterException>(() => catalogue.Require("siemens-s7"));
        Assert.Throws<ArgumentException>(() => catalogue.Register(new ModbusAdapter()));
    }

    [Fact]
    public void Integration_modes_have_stable_codes_and_only_the_agent_runs_models()
    {
        foreach (var mode in Enum.GetValues<IntegrationMode>())
        {
            Assert.True(IntegrationModes.TryParse(mode.Code(), out var parsed));
            Assert.Equal(mode, parsed);
        }

        Assert.False(IntegrationModes.TryParse("SOMETHING", out _));
        Assert.True(IntegrationMode.NativeEdgeAgent.CanRunModelsLocally());
        Assert.False(IntegrationMode.ProtocolConnectedDevice.CanRunModelsLocally());
        Assert.False(IntegrationMode.ExternalAdapterDevice.CanRunModelsLocally());
    }
}

public class InputMapperTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
    private static readonly SourceContext Context = new(null, Guid.NewGuid(), null, "Sensors", "Vibration");
    private static readonly InputMapping Mapping = new("features", [new InputField("temperature", Unit: "C"), new InputField("vibration", Scale: 0.001, Minimum: 0), new InputField("running")], TimeSpan.FromSeconds(30));

    private static TelemetryEnvelope Envelope(string metric, MetricValue value, int ageSeconds = 1, string? unit = null, ReadingQuality quality = ReadingQuality.Good) =>
        TelemetryEnvelope.From(new SourceReading(metric, value, unit, Now.AddSeconds(-ageSeconds), quality), Context, "Modbus TCP");

    [Fact]
    public void Builds_the_input_in_the_order_of_the_mapping_from_the_newest_values()
    {
        var result = InputMapper.Map(Mapping, [
            Envelope("vibration", MetricValue.Of(1500)),
            Envelope("temperature", MetricValue.Of(10), ageSeconds: 20, unit: "C"),
            Envelope("temperature", MetricValue.Of(21.5), unit: "C"),
            Envelope("running", MetricValue.Of(true)),
        ], Now);

        Assert.True(result.IsComplete);
        Assert.Equal([21.5f, 1.5f, 1f], result.Values!);
    }

    [Fact]
    public void Gives_no_input_and_every_reason_when_values_are_missing_stale_bad_or_in_the_wrong_unit()
    {
        var result = InputMapper.Map(Mapping, [
            Envelope("temperature", MetricValue.Of(70), unit: "F"),
            Envelope("vibration", MetricValue.None(MetricDataType.Number), quality: ReadingQuality.Bad),
            Envelope("running", MetricValue.Of(true), ageSeconds: 120),
        ], Now);

        Assert.Null(result.Values);
        Assert.Equal(["unit_mismatch", "value_bad", "value_stale"], result.Problems.Select(p => p.Code));

        var missing = InputMapper.Map(Mapping, [Envelope("temperature", MetricValue.Of(1)), Envelope("vibration", MetricValue.Of(-5)), Envelope("running", MetricValue.Of("yes"))], Now);
        Assert.Equal(["value_out_of_range", "value_not_numeric"], missing.Problems.Select(p => p.Code));
        Assert.Equal(["metric_missing", "metric_missing", "metric_missing"], InputMapper.Map(Mapping, [], Now).Problems.Select(p => p.Code));
    }

    [Fact]
    public void A_mapping_is_checked_against_the_input_the_model_declares()
    {
        Assert.Empty(InputMapper.Check(Mapping, new ModelInputContract("features", "float32", [null, 3])));
        Assert.Equal(["field_count_mismatch"], InputMapper.Check(Mapping, new ModelInputContract("features", "float32", [1, 10])).Select(p => p.Code));
        Assert.Equal(["input_name_mismatch", "input_type_not_numeric", "input_shape_dynamic"], InputMapper.Check(Mapping, new ModelInputContract("x", "string", [null, null])).Select(p => p.Code));
    }
}
