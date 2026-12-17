namespace EdgeAI.Domain.Rules;

/// <summary>Splits a target list into the canary wave and the full wave.</summary>
public static class CanaryPlanRule
{
    /// <summary>ceil(percent% of total), at least 1, never more than total. With a single target the canary is that target.</summary>
    public static int CanaryCount(int totalTargets, int canaryPercent)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(totalTargets);
        ArgumentOutOfRangeException.ThrowIfLessThan(canaryPercent, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(canaryPercent, 100);

        if (totalTargets == 0)
        {
            return 0;
        }

        var raw = (int)Math.Ceiling(totalTargets * canaryPercent / 100.0);
        return Math.Clamp(raw, 1, totalTargets);
    }

    /// <summary>
    /// Deterministic, class-balanced selection: targets are ordered by (class, device code) and taken round-robin
    /// so that a canary of 2 on a mixed fleet exercises both device classes whenever possible.
    /// </summary>
    public static IReadOnlyList<T> SelectCanary<T>(IReadOnlyList<T> targets, int canaryPercent, Func<T, Guid> classSelector, Func<T, string> orderSelector)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(classSelector);
        ArgumentNullException.ThrowIfNull(orderSelector);

        var count = CanaryCount(targets.Count, canaryPercent);
        if (count == 0)
        {
            return [];
        }

        var queues = targets
            .GroupBy(classSelector)
            .OrderBy(g => g.Key)
            .Select(g => new Queue<T>(g.OrderBy(orderSelector, StringComparer.Ordinal)))
            .ToList();

        var selected = new List<T>(count);
        while (selected.Count < count)
        {
            foreach (var queue in queues)
            {
                if (selected.Count == count)
                {
                    break;
                }

                if (queue.Count > 0)
                {
                    selected.Add(queue.Dequeue());
                }
            }
        }

        return selected;
    }
}
