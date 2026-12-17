using System.Diagnostics.Metrics;

namespace EdgeAI.Application.Telemetry;

/// <summary>Business metrics exported to Prometheus next to the runtime and HTTP metrics.</summary>
public static class PlatformMetrics
{
    public const string MeterName = "EdgeAI.Platform";

    private static readonly Meter Meter = new(MeterName);
    private static volatile FleetGauges _gauges = new(0, 0, 0, 0);

    static PlatformMetrics()
    {
        Meter.CreateObservableGauge("edgeai.devices.total", () => _gauges.Devices, description: "Registered devices");
        Meter.CreateObservableGauge("edgeai.devices.online", () => _gauges.Online, description: "Devices seen within the presence timeout");
        Meter.CreateObservableGauge("edgeai.devices.unhealthy", () => _gauges.Unhealthy, description: "Devices graded Unhealthy");
        Meter.CreateObservableGauge("edgeai.campaigns.active", () => _gauges.ActiveCampaigns, description: "Deployment campaigns in progress");
    }

    public static Counter<long> Inferences { get; } = Meter.CreateCounter<long>("edgeai.inferences", description: "Inferences reported by devices, by result");
    public static Counter<long> Windows { get; } = Meter.CreateCounter<long>("edgeai.telemetry.items", description: "Uploaded telemetry items, by kind and outcome");
    public static Histogram<double> WindowLatency { get; } = Meter.CreateHistogram<double>("edgeai.inference.latency", "ms", "Mean latency of each reported window");

    public static void SetFleet(FleetGauges gauges) => _gauges = gauges;
}

public sealed record FleetGauges(int Devices, int Online, int Unhealthy, int ActiveCampaigns);
