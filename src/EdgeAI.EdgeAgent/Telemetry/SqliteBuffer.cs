using System.Globalization;
using EdgeAI.EdgeAgent.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace EdgeAI.EdgeAgent.Telemetry;

public enum BufferKind
{
    InferenceWindow = 1,
    DeviceSample = 2,
    Progress = 3,
}

public sealed record BufferedItem(long RowId, BufferKind Kind, Guid ItemId, byte[] Payload, DateTimeOffset CreatedAt, int Attempts);

/// <summary>
/// Durable local queue (SQLite, WAL) for telemetry that could not be uploaded. Survives restarts; bounded by
/// payload size: when the limit is exceeded the oldest droppable rows go first (device samples before inference
/// windows); deployment progress reports are never dropped.
/// </summary>
public sealed class SqliteBuffer : IDisposable
{
    private readonly object _lock = new();
    private readonly SqliteConnection _connection;
    private int _maxMb;

    public SqliteBuffer(IOptions<AgentOptions> options) : this(options.Value.BufferFile, 256) { }

    public SqliteBuffer(string path, int maxMb)
    {
        _maxMb = Math.Max(1, maxMb);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var connectionString = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate, Cache = SqliteCacheMode.Private, Pooling = false }.ToString();
        _connection = new SqliteConnection(connectionString);
        _connection.Open();
        Execute("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;");
        Execute("""
            CREATE TABLE IF NOT EXISTS queue (
                rowid INTEGER PRIMARY KEY AUTOINCREMENT,
                kind INTEGER NOT NULL,
                item_id TEXT NOT NULL UNIQUE,
                payload BLOB NOT NULL,
                created_at TEXT NOT NULL,
                attempts INTEGER NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS ix_queue_kind ON queue(kind, rowid);
            """);
    }

    public int MaxMb
    {
        get => _maxMb;
        set
        {
            _maxMb = Math.Max(1, value);
            lock (_lock)
            {
                EnforceBound();
            }
        }
    }

    public void Enqueue(BufferKind kind, Guid itemId, byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        lock (_lock)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "INSERT OR IGNORE INTO queue (kind, item_id, payload, created_at) VALUES ($k, $id, $p, $t)";
            cmd.Parameters.AddWithValue("$k", (int)kind);
            cmd.Parameters.AddWithValue("$id", itemId.ToString());
            cmd.Parameters.AddWithValue("$p", payload);
            cmd.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            cmd.ExecuteNonQuery();
            EnforceBound();
        }
    }

    /// <summary>Oldest-first page of one kind.</summary>
    public IReadOnlyList<BufferedItem> Peek(BufferKind kind, int limit)
    {
        lock (_lock)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT rowid, kind, item_id, payload, created_at, attempts FROM queue WHERE kind = $k ORDER BY rowid LIMIT $n";
            cmd.Parameters.AddWithValue("$k", (int)kind);
            cmd.Parameters.AddWithValue("$n", limit);
            using var reader = cmd.ExecuteReader();
            var list = new List<BufferedItem>();
            while (reader.Read())
            {
                list.Add(new BufferedItem(reader.GetInt64(0), (BufferKind)reader.GetInt32(1), Guid.Parse(reader.GetString(2)), (byte[])reader[3],
                    DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture), reader.GetInt32(5)));
            }

            return list;
        }
    }

    public void Remove(IEnumerable<Guid> itemIds)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        lock (_lock)
        {
            using var tx = _connection.BeginTransaction();
            foreach (var id in itemIds)
            {
                using var cmd = _connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM queue WHERE item_id = $id";
                cmd.Parameters.AddWithValue("$id", id.ToString());
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    public void MarkAttempt(IEnumerable<Guid> itemIds)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        lock (_lock)
        {
            using var tx = _connection.BeginTransaction();
            foreach (var id in itemIds)
            {
                using var cmd = _connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE queue SET attempts = attempts + 1 WHERE item_id = $id";
                cmd.Parameters.AddWithValue("$id", id.ToString());
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    public int Count(BufferKind? kind = null)
    {
        lock (_lock)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = kind is null ? "SELECT COUNT(*) FROM queue" : "SELECT COUNT(*) FROM queue WHERE kind = $k";
            if (kind is { } k)
            {
                cmd.Parameters.AddWithValue("$k", (int)k);
            }

            return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    public long PayloadBytes()
    {
        lock (_lock)
        {
            return PayloadBytesUnlocked();
        }
    }

    /// <summary>Drops oldest droppable rows until the payload total fits the limit. Returns rows dropped.</summary>
    internal int EnforceBound()
    {
        var limit = (long)_maxMb * 1024 * 1024;
        var dropped = 0;
        while (PayloadBytesUnlocked() > limit)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                DELETE FROM queue WHERE rowid IN (
                    SELECT rowid FROM queue WHERE kind IN (1, 2)
                    ORDER BY CASE kind WHEN 2 THEN 0 ELSE 1 END, rowid LIMIT 5)
                """;
            var n = cmd.ExecuteNonQuery();
            if (n == 0)
            {
                break;
            }

            dropped += n;
        }

        return dropped;
    }

    private long PayloadBytesUnlocked()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT COALESCE(SUM(LENGTH(payload)), 0) FROM queue";
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private void Execute(string sql)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public void Dispose() => _connection.Dispose();
}
