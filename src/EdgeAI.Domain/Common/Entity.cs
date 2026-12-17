namespace EdgeAI.Domain.Common;

/// <summary>Base for uuid-keyed entities. Ids are time-ordered UUIDv7, generated in the application (portable to PostgreSQL 17 and 18).</summary>
public abstract class Entity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
}
