using EdgeAI.Shared.Agent;

namespace EdgeAI.EdgeAgent.Problems;

/// <summary>Words the platform knows for the category of a problem (EdgeAI.Integration.ErrorCategory).</summary>
public static class ProblemCategory
{
    public const string Connection = "Connection";
    public const string Authentication = "Authentication";
    public const string Timeout = "Timeout";
    public const string Configuration = "Configuration";
    public const string DataQuality = "DataQuality";
    public const string Device = "Device";
    public const string Runtime = "Runtime";
    public const string Deployment = "Deployment";
}

/// <summary>Words the platform knows for how bad a problem is.</summary>
public static class ProblemSeverity
{
    public const string Info = "Info";
    public const string Warning = "Warning";
    public const string Error = "Error";
    public const string Critical = "Critical";
}

/// <summary>
/// Problems waiting to be sent to the platform (POST /api/agent/errors). Repeats of the same problem are counted in one entry; the
/// order of "it happened" and "it is fixed" is kept, so the platform opens and closes the error in the order the device saw it.
/// Bounded: when the platform stays away for long, the oldest entries go.
/// </summary>
public sealed class ProblemJournal(TimeProvider clock)
{
    public const int MaxPending = 200;

    private readonly object _lock = new();
    private readonly List<Entry> _pending = [];
    /// <summary>Problems reported as happening and not reported as fixed since: only these can be closed by <see cref="Clear"/>.</summary>
    private readonly HashSet<(string Component, string Code)> _open = [];

    public ProblemJournal() : this(TimeProvider.System) { }

    public int Dropped { get; private set; }

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _pending.Count;
            }
        }
    }

    public bool IsOpen(string component, string code)
    {
        lock (_lock)
        {
            return _open.Contains((component, code));
        }
    }

    /// <summary>Something is wrong and stays wrong until it is fixed or an operator resolves it.</summary>
    public void Report(string component, string code, string category, string severity, string message, string? detail = null, DateTimeOffset? at = null)
    {
        lock (_lock)
        {
            _open.Add((component, code));
            Add(component, code, category, severity, message, detail, at ?? clock.GetUtcNow(), count: 1, fix: null);
        }
    }

    /// <summary>The agent repaired a problem (or it happened and was repaired at once, like a restart after a crash).</summary>
    public void Fixed(string component, string code, string category, string severity, string message, string fix, string? detail = null, int count = 1, DateTimeOffset? at = null)
    {
        lock (_lock)
        {
            _open.Remove((component, code));
            Add(component, code, category, severity, message, detail, at ?? clock.GetUtcNow(), count, fix);
        }
    }

    /// <summary>A problem reported earlier has gone. Nothing is sent when it was never reported.</summary>
    public bool Clear(string component, string code, string category, string severity, string message, string fix)
    {
        lock (_lock)
        {
            if (!_open.Remove((component, code)))
            {
                return false;
            }

            Add(component, code, category, severity, message, null, clock.GetUtcNow(), count: 0, fix);
            return true;
        }
    }

    /// <summary>The oldest entries, removed from the journal. Give them back with <see cref="PutBack"/> when they could not be sent.</summary>
    public IReadOnlyList<AgentErrorReport> Take(int max)
    {
        lock (_lock)
        {
            var taken = _pending.Take(max).Select(e => e.ToReport()).ToList();
            _pending.RemoveRange(0, taken.Count);
            return taken;
        }
    }

    /// <summary>Entries that could not be sent go back to the front, before what was added in the meantime.</summary>
    public void PutBack(IReadOnlyList<AgentErrorReport> reports)
    {
        ArgumentNullException.ThrowIfNull(reports);
        lock (_lock)
        {
            _pending.InsertRange(0, reports.Select(Entry.From));
            Trim();
        }
    }

    private void Add(string component, string code, string category, string severity, string message, string? detail, DateTimeOffset at, int count, string? fix)
    {
        var isFix = fix is not null;
        // Only the newest entry of a problem takes repeats, and only of the same kind: "happened" after "fixed" is a new incident.
        var last = _pending.FindLast(e => e.Component == component && e.Code == code);
        if (last is not null && last.Fixed == isFix)
        {
            last.Count += count;
            last.LastAt = at > last.LastAt ? at : last.LastAt;
            last.Message = message;
            last.Detail = detail ?? last.Detail;
            last.Fix = fix ?? last.Fix;
            if (Rank(severity) > Rank(last.Severity))
            {
                last.Severity = severity;
            }

            return;
        }

        _pending.Add(new Entry { Component = component, Code = code, Category = category, Severity = severity, Message = message, Detail = detail, FirstAt = at, LastAt = at, Count = count, Fixed = isFix, Fix = fix });
        Trim();
    }

    private void Trim()
    {
        while (_pending.Count > MaxPending)
        {
            _pending.RemoveAt(0);
            Dropped++;
        }
    }

    private static int Rank(string severity) => severity switch
    {
        ProblemSeverity.Critical => 3,
        ProblemSeverity.Error => 2,
        ProblemSeverity.Warning => 1,
        _ => 0,
    };

    private sealed class Entry
    {
        public required string Component { get; init; }
        public required string Code { get; init; }
        public required string Category { get; init; }
        public required string Severity { get; set; }
        public required string Message { get; set; }
        public string? Detail { get; set; }
        public DateTimeOffset FirstAt { get; init; }
        public DateTimeOffset LastAt { get; set; }
        public int Count { get; set; }
        public bool Fixed { get; init; }
        public string? Fix { get; set; }

        public AgentErrorReport ToReport() => new(Component, Code, Category, Severity, Message, Detail, FirstAt, LastAt, Count, Fixed, Fix);

        public static Entry From(AgentErrorReport r) => new()
        {
            Component = r.Component, Code = r.Code, Category = r.Category, Severity = r.Severity, Message = r.Message, Detail = r.Detail,
            FirstAt = r.FirstAt, LastAt = r.LastAt, Count = r.Count, Fixed = r.Fixed, Fix = r.Fix,
        };
    }
}
