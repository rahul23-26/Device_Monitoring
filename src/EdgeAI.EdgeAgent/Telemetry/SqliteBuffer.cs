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

/// <summary>A damaged buffer file the agent set aside at start, and why.</summary>
public sealed record BufferRecovery(string SetAsidePath, string Reason);

/// <summary>
/// Durable local queue (SQLite, WAL) for telemetry that could not be uploaded. Survives restarts; bounded by
/// payload size: when the limit is exceeded the oldest droppable rows go first (device samples before inference
/// windows); deployment progress reports are never dropped. A file that is damaged (a power cut at the wrong moment,
/// a bad sector) is moved aside at start and a new one is made: the agent keeps working instead of failing on every write.
/// </summary>
public sealed class SqliteBuffer : IDisposable
{
    /// <summary>Name part of a damaged file that was set aside: buffer.db.damaged-yyyyMMddHHmmss.</summary>
    public const string DamagedMarker = ".damaged-";

    private readonly object _lock = new();
    private readonly SqliteConnection _connection;
    private int _maxMb;

    public SqliteBuffer(IOptions<AgentOptions> options) : this(options.Value.BufferFile, 256) { }

    public SqliteBuffer(string path, int maxMb)
    {
        _maxMb = Math.Max(1, maxMb);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        try
        {
            _connection = Open(path);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is SqliteCorrupt or SqliteNotADatabase)
        {
            Recovery = new BufferRecovery(SetAside(path), ex.Message);
            _connection = Open(path);
        }
    }

    /// <summary>Set when the file found at start was damaged and replaced by a new one.</summary>
    public BufferRecovery? Recovery { get; }

    private const int SqliteCorrupt = 11;
    private const int SqliteNotADatabase = 26;

    private static SqliteConnection Open(string path)
    {
        var connectionString = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate, Cache = SqliteCacheMode.Private, Pooling = false }.ToString();
        var connection = new SqliteConnection(connectionString);
        try
        {
            connection.Open();
            Execute(connection, "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;");
            Execute(connection, """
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
            using var check = connection.CreateCommand();
            check.CommandText = "PRAGMA quick_check";
            var verdict = Convert.ToString(check.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (!string.Equals(verdict, "ok", StringComparison.OrdinalIgnoreCase))
            {
                throw new SqliteException($"The buffer file is damaged: {verdict}", SqliteCorrupt);
            }

            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Moves the damaged file and its journal next to it under a new name; returns the new name.</summary>
    private static string SetAside(string path)
    {
        var aside = path + DamagedMarker + DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        File.Move(path, aside);
        foreach (var suffix in new[] { "-wal", "-shm" })
        {
            if (File.Exists(path + suffix))
            {
                File.Move(path + suffix, aside + suffix);
            }
        }

        return aside;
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

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    /// <summary>Gives back the space of deleted rows to the disk (when the disk is almost full).</summary>
    public void Compact()
    {
        lock (_lock)
        {
            Execute(_connection, "PRAGMA wal_checkpoint(TRUNCATE); VACUUM;");
        }
    }

    public void Dispose() => _connection.Dispose();
}
