using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace EdgeAI.Infrastructure.Persistence;

/// <summary>
/// Used by `dotnet ef` only. The connection string is read from EDGEAI_DB_CONNECTION; adding a migration or
/// generating a script does not open a connection, so a placeholder is enough for those commands.
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<EdgeAiDbContext>
{
    public EdgeAiDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("EDGEAI_DB_CONNECTION")
            ?? "Host=localhost;Port=5432;Database=edgeai;Username=edgeai;Password=design-time-placeholder";

        var options = new DbContextOptionsBuilder<EdgeAiDbContext>();
        EdgeAiDbContextOptions.Configure(options, connectionString);
        return new EdgeAiDbContext(options.Options);
    }
}
