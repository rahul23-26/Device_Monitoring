namespace EdgeAI.Application.Abstractions;

/// <summary>
/// Lets a background job act as a named actor for everything resolved in its scope (audit entries, created-by columns), instead of the
/// anonymous system actor a scope without a request has. Set it once, right after creating the scope.
/// </summary>
public sealed class ActorOverride
{
    public ICurrentActor? Actor { get; set; }
}

public static class ActorOverrideExtensions
{
    /// <summary>Acts as <paramref name="actor"/> until the result is disposed, then as before.</summary>
    public static IDisposable Use(this ActorOverride actorOverride, ICurrentActor actor)
    {
        ArgumentNullException.ThrowIfNull(actorOverride);
        var previous = actorOverride.Actor;
        actorOverride.Actor = actor;
        return new Restore(actorOverride, previous);
    }

    private sealed class Restore(ActorOverride actorOverride, ICurrentActor? previous) : IDisposable
    {
        public void Dispose() => actorOverride.Actor = previous;
    }
}
