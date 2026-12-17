using EdgeAI.EdgeAgent;
using EdgeAI.EdgeAgent.Commands;
using EdgeAI.EdgeAgent.Configuration;
using EdgeAI.EdgeAgent.Deployment;
using EdgeAI.EdgeAgent.Identity;
using EdgeAI.EdgeAgent.Inference;
using EdgeAI.EdgeAgent.Platform;
using EdgeAI.EdgeAgent.Sensors;
using EdgeAI.EdgeAgent.Simulation;
using EdgeAI.EdgeAgent.Telemetry;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

// Configuration: agent.json next to the binary or at /etc/edgeai/agent.json, then EDGEAGENT_* environment variables.
var builder = Host.CreateApplicationBuilder(args);
builder.Configuration.AddJsonFile("agent.json", optional: true, reloadOnChange: false);
builder.Configuration.AddJsonFile("/etc/edgeai/agent.json", optional: true, reloadOnChange: false);
builder.Configuration.AddEnvironmentVariables("EDGEAGENT_");
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(o =>
{
    o.SingleLine = true;
    o.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ ";
    o.UseUtcTimestamp = true;
});

builder.Services.AddOptions<AgentOptions>().Bind(builder.Configuration.GetSection(AgentOptions.SectionName))
    .Validate(o => !string.IsNullOrWhiteSpace(o.DeviceCode), "Agent:DeviceCode is required.")
    .Validate(o => !string.IsNullOrWhiteSpace(o.ApiBaseUrl), "Agent:ApiBaseUrl is required.")
    .ValidateOnStart();

builder.Services.AddSingleton<AgentState>();
builder.Services.AddSingleton<FaultInjection>();
builder.Services.AddSingleton<CertificateStore>();
builder.Services.AddSingleton<PlatformApiClient>();
builder.Services.AddSingleton<EnrollmentService>();
builder.Services.AddSingleton<SqliteBuffer>();
builder.Services.AddSingleton<ResourceSampler>();
builder.Services.AddSingleton<ModelStore>();
builder.Services.AddSingleton<PackageDownloader>();
builder.Services.AddSingleton<Func<IInferenceRuntime>>(sp =>
{
    var o = sp.GetRequiredService<IOptions<AgentOptions>>().Value;
    return o.InferenceRuntime.Equals("Http", StringComparison.OrdinalIgnoreCase)
        ? () => new HttpInferenceRuntime(new Uri(o.HttpRuntimeUrl.TrimEnd('/') + "/"), o.InferenceThreads)
        : () => new OnnxInProcessRuntime(o.InferenceThreads);
});
builder.Services.AddSingleton<Func<ISensorSource>>(sp =>
{
    var o = sp.GetRequiredService<IOptions<AgentOptions>>().Value;
    var state = sp.GetRequiredService<AgentState>();
    var faults = sp.GetRequiredService<FaultInjection>();
    var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("Sensors");
    return () => state.Configuration.SensorSource.Equals("mqtt", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(o.MqttHost)
        ? new MqttSensorSource(o.MqttHost, o.MqttTls ? o.MqttPort : o.MqttPort, state.DeviceId ?? Guid.Empty, logger)
        : new SimulatedSensorSource(faults, state.Configuration.SensorRateHz, o.DeviceCode.GetHashCode(StringComparison.Ordinal));
});
builder.Services.AddSingleton<HealthChecker>();
builder.Services.AddSingleton<MqttConnection>();
builder.Services.AddSingleton<ICommandChannel>(sp => sp.GetRequiredService<MqttConnection>());
builder.Services.AddSingleton<IProgressReporter, ProgressReporter>();
builder.Services.AddSingleton<DeploymentExecutor>();
builder.Services.AddSingleton<CommandDispatcher>();
builder.Services.AddSingleton<InferencePipeline>();
builder.Services.AddSingleton<TelemetryUploader>();
builder.Services.AddHostedService<AgentWorker>();

await builder.Build().RunAsync();
