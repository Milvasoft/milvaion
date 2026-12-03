using Microsoft.Data.Sqlite;

namespace Milvasoft.Milvaion.Sdk.Worker.ExternalScheduler;

/// <summary>
/// One external scheduler event waiting to be sent.
/// </summary>
/// <param name="Queue">Target queue.</param>
/// <param name="Body">Serialized message.</param>
public sealed record ExternalEvent(string Queue, byte[] Body);

/// <summary>
/// An external scheduler event read from the durable outbox.
/// </summary>
public sealed record StoredExternalEvent(long Id, string Queue, byte[] Body);

/// <summary>
/// Local SQLite file that keeps external scheduler events in arrival order while the broker is unreachable.
/// Only the background publisher uses it, from one thread at a time.
/// </summary>
public sealed class ExternalEventOutbox
{
    private readonly string _connectionString;
    private readonly int _maxSize;

    /// <summary>
    /// Opens (and creates if needed) the outbox file <paramref name="filePath"/>.
    /// </summary>
    public ExternalEventOutbox(string filePath, int maxSize)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(filePath));

        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        _connectionString = new SqliteConnectionStringBuilder { DataSource = filePath, Pooling = false }.ToString();
        _maxSize = Math.Max(1, maxSize);

        using var connection = Open();
        using var cmd = connection.CreateCommand();

        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA busy_timeout=5000;
            CREATE TABLE IF NOT EXISTS ExternalEvents (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Queue TEXT NOT NULL,
                Body BLOB NOT NULL,
                CreatedAt TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Appends events in order. Returns how many of the oldest events were dropped to stay within the size limit.
    /// </summary>
    public int Append(IReadOnlyList<ExternalEvent> events)
    {
        if (events.Count == 0)
            return 0;

        using var connection = Open();
        using var transaction = connection.BeginTransaction();

        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO ExternalEvents (Queue, Body, CreatedAt) VALUES ($queue, $body, $createdAt)";

            var queue = insert.Parameters.Add("$queue", SqliteType.Text);
            var body = insert.Parameters.Add("$body", SqliteType.Blob);
            var createdAt = insert.Parameters.Add("$createdAt", SqliteType.Text);

            foreach (var e in events)
            {
                queue.Value = e.Queue;
                body.Value = e.Body;
                createdAt.Value = DateTime.UtcNow.ToString("O");
                insert.ExecuteNonQuery();
            }
        }

        int dropped;

        using (var trim = connection.CreateCommand())
        {
            trim.Transaction = transaction;
            trim.CommandText = """
                DELETE FROM ExternalEvents
                WHERE Id IN (SELECT Id FROM ExternalEvents ORDER BY Id LIMIT MAX(0, (SELECT COUNT(*) FROM ExternalEvents) - $max))
                """;
            trim.Parameters.AddWithValue("$max", _maxSize);
            dropped = trim.ExecuteNonQuery();
        }

        transaction.Commit();

        return dropped;
    }

    /// <summary>
    /// Returns the oldest <paramref name="count"/> events, oldest first.
    /// </summary>
    public List<StoredExternalEvent> Peek(int count)
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();

        cmd.CommandText = "SELECT Id, Queue, Body FROM ExternalEvents ORDER BY Id LIMIT $count";
        cmd.Parameters.AddWithValue("$count", count);

        var result = new List<StoredExternalEvent>();

        using var reader = cmd.ExecuteReader();

        while (reader.Read())
            result.Add(new StoredExternalEvent(reader.GetInt64(0), reader.GetString(1), (byte[])reader.GetValue(2)));

        return result;
    }

    /// <summary>
    /// Removes a sent event.
    /// </summary>
    public void Remove(long id)
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();

        cmd.CommandText = "DELETE FROM ExternalEvents WHERE Id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Number of events waiting.
    /// </summary>
    public long Count()
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();

        cmd.CommandText = "SELECT COUNT(*) FROM ExternalEvents";

        return (long)cmd.ExecuteScalar();
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }
}
