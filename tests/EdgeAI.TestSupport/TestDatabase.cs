using EdgeAI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace EdgeAI.TestSupport;

/// <summary>
/// Provides a PostgreSQL database for tests.
/// Order of preference: EDGEAI_TEST_DB (an existing server; a throw-away database is created per run),
/// then a Testcontainers postgres:18 container when Docker is available. Otherwise database tests are skipped.
/// </summary>
public sealed class TestDatabase : IAsyncLifetime
{
    private PostgreSqlContainer? _container;
    private string? _adminConnection;
    private string _databaseName = "edgeai_test_" + Guid.NewGuid().ToString("N")[..8];
    private readonly List<string> _extraDatabases = [];

    public static bool IsAvailable =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("EDGEAI_TEST_DB")) || DockerProbe.IsAvailable;

    public string ConnectionString { get; private set; } = string.Empty;

    public static string RepositoryRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "EdgeAI.slnx")))
            {
                dir = dir.Parent;
            }

            return dir?.FullName ?? throw new InvalidOperationException("Repository root (EdgeAI.slnx) not found.");
        }
    }

    public async Task InitializeAsync()
    {
        var external = Environment.GetEnvironmentVariable("EDGEAI_TEST_DB");
        if (!string.IsNullOrWhiteSpace(external))
        {
            _adminConnection = external;
        }
        else if (DockerProbe.IsAvailable)
        {
            _container = new PostgreSqlBuilder("postgres:18").Build();
            await _container.StartAsync();
            _adminConnection = _container.GetConnectionString();
        }
        else
        {
            return;
        }

        await using (var admin = new NpgsqlConnection(_adminConnection))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{_databaseName}\"", admin);
            await create.ExecuteNonQueryAsync();
        }

        ConnectionString = new NpgsqlConnectionStringBuilder(_adminConnection) { Database = _databaseName }.ConnectionString;
    }

    /// <summary>A second, empty database on the same server; removed with the first.</summary>
    public async Task<string> CreateEmptyDatabaseAsync()
    {
        var name = "edgeai_test_" + Guid.NewGuid().ToString("N")[..8];
        await using var admin = new NpgsqlConnection(_adminConnection);
        await admin.OpenAsync();
        await using var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", admin);
        await create.ExecuteNonQueryAsync();
        _extraDatabases.Add(name);
        return new NpgsqlConnectionStringBuilder(_adminConnection) { Database = name }.ConnectionString;
    }

    public async Task DisposeAsync()
    {
        if (_adminConnection is null)
        {
            return;
        }

        NpgsqlConnection.ClearAllPools();
        await using (var admin = new NpgsqlConnection(_adminConnection))
        {
            await admin.OpenAsync();
            foreach (var name in _extraDatabases.Prepend(_databaseName))
            {
                await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", admin);
                await drop.ExecuteNonQueryAsync();
            }
        }

        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    public EdgeAiDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<EdgeAiDbContext>();
        EdgeAiDbContextOptions.Configure(options, ConnectionString);
        return new EdgeAiDbContext(options.Options);
    }

    public async Task RunSqlFileAsync(string relativePath, string? connectionString = null)
    {
        var sql = await File.ReadAllTextAsync(Path.Combine(RepositoryRoot, relativePath));
        await using var conn = new NpgsqlConnection(connectionString ?? ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<T?> ScalarAsync<T>(string sql, string? connectionString = null)
    {
        await using var conn = new NpgsqlConnection(connectionString ?? ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        var result = await cmd.ExecuteScalarAsync();
        return result is null or DBNull ? default : (T)Convert.ChangeType(result, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }
}

internal static class DockerProbe
{
    private static readonly Lazy<bool> Probe = new(() =>
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DOCKER_HOST")))
        {
            return true;
        }

        if (OperatingSystem.IsWindows())
        {
            return File.Exists(@"\\.\pipe\docker_engine");
        }

        return File.Exists("/var/run/docker.sock");
    });

    public static bool IsAvailable => Probe.Value;
}

/// <summary>Fact that is skipped when no PostgreSQL is reachable (no EDGEAI_TEST_DB and no Docker).</summary>
public sealed class DatabaseFactAttribute : FactAttribute
{
    public DatabaseFactAttribute()
    {
        if (!TestDatabase.IsAvailable)
        {
            Skip = "Set EDGEAI_TEST_DB to a PostgreSQL connection string (a throw-away database is created) or start Docker.";
        }
    }
}
