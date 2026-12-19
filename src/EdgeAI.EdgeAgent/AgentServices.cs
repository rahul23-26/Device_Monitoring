using EdgeAI.EdgeAgent.Commands;
using EdgeAI.EdgeAgent.Configuration;
using EdgeAI.EdgeAgent.Deployment;
using EdgeAI.EdgeAgent.Identity;
using EdgeAI.EdgeAgent.Inference;
using EdgeAI.EdgeAgent.Platform;
using EdgeAI.EdgeAgent.Problems;
using EdgeAI.EdgeAgent.Sensors;
using EdgeAI.EdgeAgent.Simulation;
using EdgeAI.EdgeAgent.Telemetry;
using EdgeAI.EdgeAgent.Training;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EdgeAI.EdgeAgent;

/// <summary>Service registration of the agent, separate from Program so that a test can compose the real object graph.</summary>
public static class AgentServices
{
    /// <summary>The source in use: the device's own setting wins over the platform's. Also reported with every heartbeat.</summary>
    internal static string SelectSource(AgentOptions options, AgentState state) =>
        (string.IsNullOrWhiteSpace(options.SensorSource) ? state.Configuration.SensorSource : options.SensorSource).Trim().ToLowerInvariant();

    public static IServiceCollection AddEdgeAgent(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddOptions<AgentOptions>().Bind(configuration.GetSection(AgentOptions.SectionName))
            .Validate(o => !string.IsNullOrWhiteSpace(o.DeviceCode), "Agent:DeviceCode is required.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.ApiBaseUrl), "Agent:ApiBaseUrl is required.")
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ProblemJournal>();
        services.AddSingleton<AgentState>();
        services.AddSingleton<FaultInjection>();
        services.AddSingleton<CertificateStore>();
        services.AddSingleton<PlatformApiClient>();
        services.AddSingleton<EnrollmentService>();
        services.AddSingleton<SqliteBuffer>();
        services.AddSingleton<ResourceSampler>();
        services.AddSingleton<ModelStore>();
        services.AddSingleton<PackageDownloader>();
        services.AddSingleton<Func<IInferenceRuntime>>(sp =>
        {
            var o = sp.GetRequiredService<IOptions<AgentOptions>>().Value;
            return o.InferenceRuntime.Equals("Http", StringComparison.OrdinalIgnoreCase)
                ? () => new HttpInferenceRuntime(new Uri(o.HttpRuntimeUrl.TrimEnd('/') + "/"), o.InferenceThreads)
                : () => new OnnxInProcessRuntime(o.InferenceThreads);
        });
        services.AddSingleton<Func<ISensorSource>>(sp =>
        {
            var o = sp.GetRequiredService<IOptions<AgentOptions>>().Value;
            var state = sp.GetRequiredService<AgentState>();
            var faults = sp.GetRequiredService<FaultInjection>();
            var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("Sensors");
            return () =>
            {
                var source = SelectSource(o, state);
                switch (source)
                {
                    case SensorSources.System:
                        return new SystemSensorSource(state.Configuration.SensorRateHz, o.DataDirectory, logger);
                    case SensorSources.Simulated:
                        logger.LogWarning("This device generates its sensor data (source 'simulated'); the platform marks it as simulated");
                        return new SimulatedSensorSource(faults, state.Configuration.SensorRateHz, o.DeviceCode.GetHashCode(StringComparison.Ordinal));
                    case SensorSources.Mqtt when !string.IsNullOrWhiteSpace(o.SensorMqttHost):
                        return new MqttSensorSource(o.SensorMqttHost, o.SensorMqttPort, state.DeviceId ?? Guid.Empty, logger);
                    case SensorSources.Mqtt when !string.IsNullOrWhiteSpace(o.MqttHost) && !o.MqttTls: // development: one broker for everything
                        return new MqttSensorSource(o.MqttHost, o.MqttPort, state.DeviceId ?? Guid.Empty, logger);
                    case SensorSources.Mqtt:
                        return new UnavailableSensorSource(source, "Agent:SensorMqttHost is empty", logger);
                    default:
                        return new UnavailableSensorSource(source, "this agent does not know it (known: " + string.Join(", ", SensorSources.All) + ")", logger);
                }
            };
        });
        services.AddSingleton<HealthChecker>();
        services.AddSingleton<MqttConnection>();
        services.AddSingleton<ICommandChannel>(sp => sp.GetRequiredService<MqttConnection>());
        services.AddSingleton<IProgressReporter, ProgressReporter>();
        services.AddSingleton<DeploymentExecutor>();
        services.AddSingleton<CommandDispatcher>();
        services.AddSingleton<HttpCommandPoller>();
        services.AddSingleton<TargetPoller>();
        services.AddSingleton<ReadingLog>();
        services.AddSingleton<ReadingUploader>();
        services.AddSingleton<AutoTrainer>();
        services.AddSingleton<InferencePipeline>();
        services.AddSingleton<TelemetryUploader>();
        services.AddSingleton<ProblemUploader>();
        services.AddSingleton<WindowsEventLog>();
        services.AddSingleton<SelfHealer>();
        services.AddHostedService<AgentWorker>();
        return services;
    }
}
