namespace EdgeAI.Domain.Rules;

public sealed record CanaryHealthInput(
    int TargetsTotal,
    int TargetsHealthy,
    int TargetsFailed,
    int TargetsPending,
    int InferenceCount,
    int FailureCount,
    float P95LatencyMs,
    TimeSpan Elapsed,
    int AnomalyCount = 0);

public enum HealthVerdict
{
    /// <summary>Keep observing: window not elapsed or not enough samples, and nothing failed yet.</summary>
    Undecided,
    Pass,
    Fail,
}

public sealed record HealthEvaluation(HealthVerdict Verdict, string Reason, double ErrorRate);

/// <summary>
/// Canary health policy. Fail fast on any failed target or threshold breach; pass only after the window elapsed,
/// every target is healthy and enough inferences were observed.
/// </summary>
public static class HealthPolicy
{
    public static HealthEvaluation Evaluate(CanaryHealthInput input, TimeSpan window, decimal maxErrorRate, int maxP95LatencyMs, int minSamples, decimal maxAnomalyRate = 1m)
    {
        ArgumentNullException.ThrowIfNull(input);

        var errorRate = input.InferenceCount == 0 ? 0d : (double)input.FailureCount / input.InferenceCount;

        if (input.TargetsFailed > 0)
        {
            return new HealthEvaluation(HealthVerdict.Fail, $"{input.TargetsFailed} canary target(s) failed installation or health check.", errorRate);
        }

        if (input.InferenceCount >= minSamples && errorRate > (double)maxErrorRate)
        {
            return new HealthEvaluation(HealthVerdict.Fail, $"Error rate {errorRate:P1} exceeds limit {maxErrorRate:P1}.", errorRate);
        }

        if (input.InferenceCount >= minSamples && input.P95LatencyMs > maxP95LatencyMs)
        {
            return new HealthEvaluation(HealthVerdict.Fail, $"p95 latency {input.P95LatencyMs:F0} ms exceeds limit {maxP95LatencyMs} ms.", errorRate);
        }

        // A model that calls most of the normal traffic anomalous answers quickly and without errors, but is useless.
        if (input.InferenceCount >= minSamples && input.InferenceCount > 0 && (decimal)input.AnomalyCount / input.InferenceCount is var anomalyRate && anomalyRate > maxAnomalyRate)
        {
            return new HealthEvaluation(HealthVerdict.Fail, $"Anomaly rate {anomalyRate:P0} exceeds limit {maxAnomalyRate:P0}.", errorRate);
        }

        if (input.Elapsed < window)
        {
            return new HealthEvaluation(HealthVerdict.Undecided, "Health window still open.", errorRate);
        }

        if (input.TargetsHealthy < input.TargetsTotal)
        {
            // Window elapsed but some targets never reported healthy (offline or stuck): treat as failure, the rollout must not continue blind.
            return new HealthEvaluation(HealthVerdict.Fail, $"Only {input.TargetsHealthy}/{input.TargetsTotal} canary targets reported healthy before the window closed.", errorRate);
        }

        if (input.InferenceCount < minSamples)
        {
            return new HealthEvaluation(HealthVerdict.Fail, $"Only {input.InferenceCount} inferences observed; at least {minSamples} required to judge health.", errorRate);
        }

        return new HealthEvaluation(HealthVerdict.Pass, "All canary targets healthy within thresholds.", errorRate);
    }
}
