namespace EdgeAI.Infrastructure.Tests;

/// <summary>xUnit requires the collection definition to live in the test assembly itself.</summary>
[CollectionDefinition(Name)]
public sealed class DatabaseCollection : ICollectionFixture<TestDatabase>
{
    public const string Name = "database";
}
