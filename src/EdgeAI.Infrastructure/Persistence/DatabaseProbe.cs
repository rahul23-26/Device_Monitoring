using System.Diagnostics;
using EdgeAI.Application.SystemConfig;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace EdgeAI.Infrastructure.Persistence;

public sealed class DatabaseProbe(IDbContextFactory<EdgeAiDbContext> databases, ILogger<DatabaseProbe> logger) : IDatabaseProbe
{
    private const int TimeoutSeconds = 3;

    public async Task<DatabaseStateDto> ProbeAsync(CancellationToken ct)
    {
        try
        {
            string connectionString;
            await using (var db = await databases.CreateDbContextAsync(ct))
            {
                connectionString = db.Database.GetConnectionString()!;
            }

            // Its own small pool: a full pool of normal connections must not look like a database that is down.
            var settings = new NpgsqlConnectionStringBuilder(connectionString) { Timeout = TimeoutSeconds, CommandTimeout = TimeoutSeconds, MaxPoolSize = 2, ApplicationName = "edgeai-probe" };
            var watch = Stopwatch.StartNew();
            await using var connection = new NpgsqlConnection(settings.ConnectionString);
            await connection.OpenAsync(ct);
            await using var command = new NpgsqlCommand("SELECT current_database()", connection);
            var name = (string?)await command.ExecuteScalarAsync(ct);
            return new DatabaseStateDto(true, "PostgreSQL " + connection.PostgreSqlVersion, name, Math.Round(watch.Elapsed.TotalMilliseconds, 1));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The reason can contain host and user names, so it goes to the log only.
            logger.LogWarning("The database does not answer: {Error}", ex.Message);
            return new DatabaseStateDto(false, null, null, null);
        }
    }
}
