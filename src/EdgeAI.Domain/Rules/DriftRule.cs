using EdgeAI.Domain.Enums;

namespace EdgeAI.Domain.Rules;

/// <summary>Population Stability Index thresholds (B-13): &lt;0.1 none, 0.1-0.25 warning, &gt;0.25 critical.</summary>
public static class DriftRule
{
    public const float WarningPsi = 0.10f;
    public const float CriticalPsi = 0.25f;

    public static DriftLevel Classify(float psi, float warning = WarningPsi, float critical = CriticalPsi) =>
        psi >= critical ? DriftLevel.Critical : psi >= warning ? DriftLevel.Warning : DriftLevel.None;

    /// <summary>
    /// PSI = Σ (observed% - baseline%) · ln(observed% / baseline%) over histogram bins, with a small epsilon so empty bins do not explode.
    /// </summary>
    public static float ComputePsi(IReadOnlyList<long> baselineCounts, IReadOnlyList<long> observedCounts)
    {
        ArgumentNullException.ThrowIfNull(baselineCounts);
        ArgumentNullException.ThrowIfNull(observedCounts);
        if (baselineCounts.Count != observedCounts.Count || baselineCounts.Count == 0)
        {
            throw new ArgumentException("Histogram bin counts must match and be non-empty.");
        }

        const double epsilon = 1e-4;
        double baseTotal = Math.Max(1, baselineCounts.Sum());
        double obsTotal = Math.Max(1, observedCounts.Sum());
        double psi = 0;
        for (var i = 0; i < baselineCounts.Count; i++)
        {
            var b = Math.Max(epsilon, baselineCounts[i] / baseTotal);
            var o = Math.Max(epsilon, observedCounts[i] / obsTotal);
            psi += (o - b) * Math.Log(o / b);
        }

        return (float)psi;
    }

    /// <summary>z = |observedMean - baselineMean| / (baselineStd / sqrt(n)); 0 when baseline std is 0.</summary>
    public static float MeanShiftZ(double baselineMean, double baselineStd, double observedMean, int sampleCount)
    {
        if (baselineStd <= 0 || sampleCount <= 0)
        {
            return 0;
        }

        return (float)(Math.Abs(observedMean - baselineMean) / (baselineStd / Math.Sqrt(sampleCount)));
    }
}
