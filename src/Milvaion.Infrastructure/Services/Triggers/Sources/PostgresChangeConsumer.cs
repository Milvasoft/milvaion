using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using Npgsql;
using Npgsql.Replication;
using Npgsql.Replication.PgOutput;
using Npgsql.Replication.PgOutput.Messages;
using NpgsqlTypes;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Infrastructure.Services.Triggers.Sources;

/// <summary>
/// Reads the changes of the tables of a <see cref="DatabaseTriggerConfig"/> from PostgreSQL's logical replication stream
/// (pgoutput) and hands them out as messages.
/// </summary>
/// <remarks>
/// <para>On the first receive it makes the trigger's publication (or brings its tables and operations up to date) and its
/// replication slot, and starts streaming from the slot. A transaction's changes are handed out once it committed; the
/// slot is told the transaction is done (its end LSN is confirmed) once all of its changes were acknowledged, so a
/// restart goes on after the last transaction whose runs were all created. A change given back is handed out again
/// before the next ones.</para>
/// <para>While nothing is waiting, a non-transactional logical message (PostgreSQL 14 and later) is written now and then;
/// when it comes back through the stream the slot is moved up to it, so a slot whose tables are quiet does not keep the
/// WAL of the rest of a busy database.</para>
/// <para>Ids are <c>commitLsn:index</c>: a transaction streamed again after a restart gives its changes the same ids, so
/// they start no second run.</para>
/// </remarks>
internal sealed class PostgresChangeConsumer : IQueueTriggerConsumer
{
    private readonly Guid _triggerId;
    private readonly DatabaseTriggerConfig _config;
    private readonly string _connectionString;
    private readonly NpgsqlLogSequenceNumber? _startAt;
    private readonly PushBuffer _buffer = new(capacity: 5000);
    private readonly CancellationTokenSource _stop = new();
    private readonly HashSet<string> _tables;
    private readonly HashSet<string> _operations;

    private const string _heartbeatPrefix = "milvaion-trigger-heartbeat";
    private static readonly TimeSpan _heartbeatEvery = TimeSpan.FromMinutes(1);

    private LogicalReplicationConnection _replication;
    private Task _pump;
    private string _position;
    private int _outstanding;
    private bool _heartbeats;
    private DateTime _lastHeartbeat = DateTime.UtcNow;

    private sealed record ChangePosition(NpgsqlLogSequenceNumber TransactionEnd, bool IsLast);

    private PostgresChangeConsumer(Guid triggerId, DatabaseTriggerConfig config, string connectionString, string watermark)
    {
        _triggerId = triggerId;
        _config = config;
        _connectionString = connectionString;
        _tables = new HashSet<string>(config.Tables.Select(t => Qualified(DatabaseTriggerConfig.SplitTable(t))), StringComparer.OrdinalIgnoreCase);
        _operations = [.. config.EffectiveOperations];

        if (watermark != null && NpgsqlLogSequenceNumber.TryParse(watermark, out var lsn))
        {
            _startAt = lsn;
            _position = watermark;
        }
    }

    /// <inheritdoc/>
    public string Position => _position;

    /// <summary>
    /// Checks that the database can be reached and streams logical changes. Nothing is made yet.
    /// </summary>
    /// <exception cref="EventTriggerException">It cannot, or <c>wal_level</c> is not <c>logical</c>.</exception>
    public static async Task<PostgresChangeConsumer> CreateAsync(WorkflowTrigger trigger, DatabaseTriggerConfig config, string connectionString, bool allowPrivate, CancellationToken cancellationToken)
    {
        var builder = await CheckConnectionStringAsync(connectionString, allowPrivate, cancellationToken);

        await using (var connection = new NpgsqlConnection(builder.ConnectionString))
        {
            await OpenAsync(connection, cancellationToken);
            await CheckWalLevelAsync(connection, cancellationToken);
        }

        return new PostgresChangeConsumer(trigger.Id, config, builder.ConnectionString, trigger.Watermark);
    }

    /// <summary>
    /// The connection string with Milvaion's application name, once its hosts were checked.
    /// </summary>
    public static async Task<NpgsqlConnectionStringBuilder> CheckConnectionStringAsync(string connectionString, bool allowPrivate, CancellationToken cancellationToken)
    {
        NpgsqlConnectionStringBuilder builder;

        try
        {
            builder = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException)
        {
            throw new EventTriggerException("The connection secret of a database trigger must be a PostgreSQL connection string (Host=…;Database=…;Username=…;Password=…).");
        }

        if (string.IsNullOrWhiteSpace(builder.Host))
            throw new EventTriggerException("The connection string names no host.");

        await TriggerNetwork.CheckAsync(builder.Host.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(TriggerNetwork.HostOf), allowPrivate, cancellationToken);

        builder.ApplicationName = "milvaion-trigger";
        builder.Timeout = Math.Clamp(builder.Timeout, 5, 30);
        builder.Pooling = false;

        return builder;
    }

    private static async Task OpenAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            await connection.OpenAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException && ex is not OperationCanceledException)
        {
            throw new EventTriggerException(ex is PostgresException { SqlState: "28P01" or "28000" }
                ? "PostgreSQL refused the user name or password."
                : $"PostgreSQL cannot be reached: {ex.Message}");
        }
    }

    /// <summary>
    /// The message of a server whose <c>wal_level</c> is not <c>logical</c>.
    /// </summary>
    public static string WalLevelMessage(string level)
        => $"The database's wal_level is '{level}', and change triggers need 'logical'. Run ALTER SYSTEM SET wal_level = logical and restart PostgreSQL; " +
           "on a managed database turn logical replication on (rds.logical_replication = 1 on Amazon RDS, azure.replication_support = logical on Azure, cloudsql.logical_decoding = on on Cloud SQL).";

    private static async Task CheckWalLevelAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SHOW wal_level", connection);
        var level = (string)await command.ExecuteScalarAsync(cancellationToken);

        if (!string.Equals(level, "logical", StringComparison.OrdinalIgnoreCase))
            throw new EventTriggerException(WalLevelMessage(level));
    }

    private static string Qualified((string Schema, string Name) table) => $"{table.Schema}.{table.Name}";

    private static string Quote(string identifier) => $"\"{identifier.Replace("\"", "\"\"")}\"";

    private static string QuoteTable(string table)
    {
        var (schema, name) = DatabaseTriggerConfig.SplitTable(table);

        return $"{Quote(schema)}.{Quote(name)}";
    }

    /// <summary>
    /// Makes the publication and the slot when they are not there, then starts streaming.
    /// </summary>
    private async Task StartAsync(CancellationToken cancellationToken)
    {
        var publication = _config.PublicationFor(_triggerId);
        var slot = _config.SlotFor(_triggerId);

        await using (var connection = new NpgsqlConnection(_connectionString))
        {
            await OpenAsync(connection, cancellationToken);

            try
            {
                await EnsurePublicationAsync(connection, publication, cancellationToken);
                await EnsureSlotAsync(connection, slot, cancellationToken);
            }
            catch (PostgresException ex)
            {
                throw new EventTriggerException(ex.SqlState switch
                {
                    "42501" => $"The database user may not do this: {ex.MessageText}. It needs the REPLICATION attribute and to own the tables (or a publication made for it).",
                    "42P01" => $"A table does not exist: {ex.MessageText}.",
                    "53400" => $"The database has no free replication slot: {ex.MessageText}. Raise max_replication_slots or drop slots that are not used.",
                    _ => $"The publication or slot could not be made: {ex.MessageText}",
                });
            }
        }

        _replication = new LogicalReplicationConnection(_connectionString) { WalReceiverStatusInterval = TimeSpan.FromSeconds(2) };

        try
        {
            await _replication.Open(cancellationToken);
        }
        catch (Exception ex) when (ex is NpgsqlException && ex is not OperationCanceledException)
        {
            throw new EventTriggerException(ex is PostgresException { SqlState: "42501" or "28000" }
                ? "The database user may not stream changes: it needs the REPLICATION attribute, and pg_hba.conf must allow it to connect for replication."
                : $"PostgreSQL cannot be reached for replication: {ex.Message}");
        }

        // Logical messages come with protocol 1 from PostgreSQL 14 on.
        _heartbeats = _replication.PostgreSqlVersion.Major >= 14;

        var options = new PgOutputReplicationOptions(publication, PgOutputProtocolVersion.V1, messages: _heartbeats ? true : null);
        var stream = _replication.StartReplication(new PgOutputReplicationSlot(slot), options, _stop.Token, _startAt);

        _pump = Task.Run(() => PumpAsync(stream), CancellationToken.None);
    }

    private async Task EnsurePublicationAsync(NpgsqlConnection connection, string publication, CancellationToken cancellationToken)
    {
        var publish = string.Join(", ", _config.EffectiveOperations);
        var tables = string.Join(", ", _config.Tables.Select(QuoteTable));

        await using var exists = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM pg_publication WHERE pubname = @name)", connection);
        exists.Parameters.AddWithValue("name", publication);

        if (!(bool)await exists.ExecuteScalarAsync(cancellationToken))
        {
            if (_config.Publication != null)
                throw new EventTriggerException($"The publication '{publication}' does not exist. Make it, or leave the publication empty so the trigger makes its own.");

            await using var create = new NpgsqlCommand($"CREATE PUBLICATION {Quote(publication)} FOR TABLE {tables} WITH (publish = '{publish}')", connection);
            await create.ExecuteNonQueryAsync(cancellationToken);
        }
        else if (_config.Publication == null)
        {
            // Its own publication follows the settings.
            await using var alter = new NpgsqlCommand($"ALTER PUBLICATION {Quote(publication)} SET TABLE {tables}; ALTER PUBLICATION {Quote(publication)} SET (publish = '{publish}')", connection);
            await alter.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async Task EnsureSlotAsync(NpgsqlConnection connection, string slot, CancellationToken cancellationToken)
    {
        await using var find = new NpgsqlCommand("SELECT plugin, active FROM pg_replication_slots WHERE slot_name = @name", connection);
        find.Parameters.AddWithValue("name", slot);

        await using (var reader = await find.ExecuteReaderAsync(cancellationToken))
        {
            if (await reader.ReadAsync(cancellationToken))
            {
                if (reader.GetString(0) != "pgoutput")
                    throw new EventTriggerException($"The replication slot '{slot}' uses the plugin '{reader.GetString(0)}'; change triggers need pgoutput.");

                if (reader.GetBoolean(1))
                    throw new EventTriggerException($"The replication slot '{slot}' is in use by another connection.");

                return;
            }
        }

        // A new slot starts at the end of the WAL: changes made from now on.
        await using var create = new NpgsqlCommand("SELECT 1 FROM pg_create_logical_replication_slot(@name, 'pgoutput')", connection);
        create.Parameters.AddWithValue("name", slot);
        await create.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task PumpAsync(IAsyncEnumerable<PgOutputReplicationMessage> stream)
    {
        var transaction = new List<JsonObject>();
        uint? xid = null;
        DateTime? commitTime = null;

        try
        {
            await foreach (var message in stream)
            {
                switch (message)
                {
                    case BeginMessage begin:
                        transaction.Clear();
                        xid = begin.TransactionXid;
                        commitTime = begin.TransactionCommitTimestamp;
                        break;

                    case LogicalDecodingMessage { Prefix: _heartbeatPrefix } heartbeat:
                        // Everything before it was handed out; once that is all acknowledged the slot may move up to it.
                        if (Volatile.Read(ref _outstanding) == 0)
                            Confirm(heartbeat.MessageLsn);
                        break;

                    case InsertMessage insert when Wanted(insert.Relation, "insert"):
                        transaction.Add(Change("insert", insert.Relation, await ReadRowAsync(insert.Relation, insert.NewRow), null, message.WalStart));
                        break;

                    case FullUpdateMessage update when Wanted(update.Relation, "update"):
                        var oldFull = await ReadRowAsync(update.Relation, update.OldRow);
                        transaction.Add(Change("update", update.Relation, await ReadRowAsync(update.Relation, update.NewRow), oldFull, message.WalStart));
                        break;

                    case IndexUpdateMessage update when Wanted(update.Relation, "update"):
                        var oldKey = await ReadRowAsync(update.Relation, update.Key);
                        transaction.Add(Change("update", update.Relation, await ReadRowAsync(update.Relation, update.NewRow), oldKey, message.WalStart));
                        break;

                    case UpdateMessage update when Wanted(update.Relation, "update"):
                        transaction.Add(Change("update", update.Relation, await ReadRowAsync(update.Relation, update.NewRow), null, message.WalStart));
                        break;

                    case FullDeleteMessage delete when Wanted(delete.Relation, "delete"):
                        transaction.Add(Change("delete", delete.Relation, null, await ReadRowAsync(delete.Relation, delete.OldRow), message.WalStart));
                        break;

                    case KeyDeleteMessage delete when Wanted(delete.Relation, "delete"):
                        transaction.Add(Change("delete", delete.Relation, null, await ReadRowAsync(delete.Relation, delete.Key), message.WalStart));
                        break;

                    case TruncateMessage truncate when _operations.Contains("truncate"):
                        foreach (var relation in truncate.Relations.Where(r => _tables.Contains($"{r.Namespace}.{r.RelationName}")))
                            transaction.Add(Change("truncate", relation, null, null, message.WalStart));
                        break;

                    case CommitMessage commit:
                        await HandOutAsync(transaction, commit, xid, commitTime ?? commit.TransactionCommitTimestamp);
                        transaction.Clear();
                        break;

                    case InsertMessage or UpdateMessage or DeleteMessage:
                        // A table or operation the trigger does not watch: its rows are read so the stream can go on.
                        await SkipRowsAsync(message);
                        break;
                }
            }

            _buffer.Complete(new EventTriggerException("The replication stream ended."));
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            _buffer.Complete();
        }
        catch (Exception ex)
        {
            _buffer.Complete(ex is EventTriggerException ? ex : new EventTriggerException($"The replication stream stopped: {ex.Message}", ex));
        }
    }

    private void Confirm(NpgsqlLogSequenceNumber lsn)
    {
        _replication.SetReplicationStatus(lsn);
        _position = lsn.ToString();
    }

    private bool Wanted(RelationMessage relation, string operation) => _operations.Contains(operation) && _tables.Contains($"{relation.Namespace}.{relation.RelationName}");

    private static async Task SkipRowsAsync(PgOutputReplicationMessage message)
    {
        IEnumerable<ReplicationTuple> rows = message switch
        {
            InsertMessage insert => [insert.NewRow],
            FullUpdateMessage update => [update.OldRow, update.NewRow],
            IndexUpdateMessage update => [update.Key, update.NewRow],
            UpdateMessage update => [update.NewRow],
            FullDeleteMessage delete => [delete.OldRow],
            KeyDeleteMessage delete => [delete.Key],
            _ => [],
        };

        foreach (var row in rows)
        {
            await foreach (var _ in row)
            {
                // Read and dropped.
            }
        }
    }

    private static JsonObject Change(string operation, RelationMessage relation, JsonObject row, JsonObject oldRow, NpgsqlLogSequenceNumber lsn) => new()
    {
        ["operation"] = operation,
        ["schema"] = relation.Namespace,
        ["table"] = relation.RelationName,
        ["row"] = row,
        ["oldRow"] = oldRow,
        ["lsn"] = lsn.ToString(),
    };

    private async Task HandOutAsync(List<JsonObject> changes, CommitMessage commit, uint? xid, DateTime commitTime)
    {
        var end = commit.TransactionEndLsn;

        if (changes.Count == 0)
        {
            // Nothing to start: the transaction is done once all that was handed out before it is.
            if (Volatile.Read(ref _outstanding) == 0)
                Confirm(end);

            return;
        }

        Interlocked.Add(ref _outstanding, changes.Count);

        for (var i = 0; i < changes.Count; i++)
        {
            var change = changes[i];
            change["commitLsn"] = commit.CommitLsn.ToString();
            change["transactionId"] = xid;
            change["commitTime"] = DateTime.SpecifyKind(commitTime, DateTimeKind.Utc);

            await _buffer.WriteAsync(new QueueMessage($"{commit.CommitLsn}:{i}", [], [], new ChangePosition(end, i == changes.Count - 1)) { Event = change }, _stop.Token);
        }
    }

    /// <summary>
    /// A row as JSON: numbers, booleans and JSON keep their type, everything else is the text PostgreSQL sends.
    /// </summary>
    private static async Task<JsonObject> ReadRowAsync(RelationMessage relation, ReplicationTuple tuple)
    {
        if (tuple == null)
            return null;

        var row = new JsonObject();
        var index = 0;

        await foreach (var value in tuple)
        {
            var column = relation.Columns[index++];

            if (value.IsDBNull)
            {
                row[column.ColumnName] = null;
                continue;
            }

            if (value.IsUnchangedToastedValue)
                continue;

            var text = await value.Get<string>();

            row[column.ColumnName] = Convert(column.DataTypeId, text);
        }

        return row;
    }

    /// <summary>
    /// The JSON value of a column's text, by its type.
    /// </summary>
    public static JsonNode Convert(uint typeId, string text)
    {
        switch (typeId)
        {
            case 16: // bool
                return text == "t";

            case 20 or 21 or 23 or 26: // int8, int2, int4, oid
                return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole) ? whole : text;

            case 700 or 701 or 1700: // float4, float8, numeric
                return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : text;

            case 114 or 3802: // json, jsonb
                try
                {
                    return JsonNode.Parse(text);
                }
                catch (JsonException)
                {
                    return text;
                }

            default:
                return text;
        }
    }

    public async Task<IReadOnlyList<QueueMessage>> ReceiveAsync(int max, TimeSpan wait, CancellationToken cancellationToken)
    {
        if (_replication == null)
            await StartAsync(cancellationToken);

        var messages = await _buffer.ReceiveAsync(max, wait, cancellationToken);

        if (messages.Count == 0 && _heartbeats && Volatile.Read(ref _outstanding) == 0 && DateTime.UtcNow - _lastHeartbeat > _heartbeatEvery)
        {
            _lastHeartbeat = DateTime.UtcNow;
            await HeartbeatAsync(cancellationToken);
        }

        return messages;
    }

    private async Task HeartbeatAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var emit = new NpgsqlCommand("SELECT pg_logical_emit_message(false, @prefix, '')", connection);
            emit.Parameters.AddWithValue("prefix", _heartbeatPrefix);
            await emit.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
        {
            // Without it the slot moves on with the next change of the tables.
        }
    }

    public Task AckAsync(QueueMessage message, CancellationToken cancellationToken)
    {
        // Messages are acknowledged in order: the last change of a transaction confirms the transaction.
        if (message.Native is ChangePosition position)
        {
            if (position.IsLast)
                Confirm(position.TransactionEnd);

            Interlocked.Decrement(ref _outstanding);
        }

        return Task.CompletedTask;
    }

    public Task NackAsync(QueueMessage message, CancellationToken cancellationToken)
    {
        _buffer.GiveBack(message);
        return Task.CompletedTask;
    }

    public async Task<(string, IReadOnlyList<QueueMessage>)> DescribeAsync(int max, CancellationToken cancellationToken)
    {
        var publication = _config.PublicationFor(_triggerId);
        var slot = _config.SlotFor(_triggerId);

        await using var connection = new NpgsqlConnection(_connectionString);
        await OpenAsync(connection, cancellationToken);

        var missing = new List<string>();

        foreach (var table in _config.Tables)
        {
            await using var find = new NpgsqlCommand("SELECT to_regclass(@name) IS NOT NULL", connection);
            find.Parameters.AddWithValue("name", QuoteTable(table));

            if (!(bool)await find.ExecuteScalarAsync(cancellationToken))
                missing.Add(table);
        }

        if (missing.Count > 0)
            throw new EventTriggerException($"These tables do not exist: {string.Join(", ", missing)}.");

        await using var info = new NpgsqlCommand("""
            SELECT (SELECT rolreplication OR rolsuper FROM pg_roles WHERE rolname = current_user),
                   EXISTS (SELECT 1 FROM pg_publication WHERE pubname = @publication),
                   (SELECT confirmed_flush_lsn::text FROM pg_replication_slots WHERE slot_name = @slot)
            """, connection);
        info.Parameters.AddWithValue("publication", publication);
        info.Parameters.AddWithValue("slot", slot);

        await using var reader = await info.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);

        var canReplicate = !reader.IsDBNull(0) && reader.GetBoolean(0);
        var hasPublication = reader.GetBoolean(1);
        var slotPosition = reader.IsDBNull(2) ? null : reader.GetString(2);

        var text = $"wal_level is logical and the {_config.Tables.Count} table(s) exist. "
                   + (hasPublication ? $"The publication '{publication}' is there. " : $"The publication '{publication}' is made when the trigger starts. ")
                   + (slotPosition != null ? $"The slot '{slot}' is there and goes on after {slotPosition}." : $"The slot '{slot}' is made when the trigger starts; changes from then on start runs.");

        if (!canReplicate)
            text += " The user has no REPLICATION attribute; on a managed database it may get it from a role such as rds_replication.";

        return (text, []);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _buffer.Complete();

        if (_pump != null)
        {
            try
            {
                await _pump.WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (Exception)
            {
                // Stopping.
            }
        }

        if (_replication != null)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await _replication.SendStatusUpdate(timeout.Token);
            }
            catch (Exception)
            {
                // The status sent last stays; the transactions after it come again.
            }

            await _replication.DisposeAsync();
        }

        _stop.Dispose();
    }

    /// <summary>
    /// Drops the slot and the publication the trigger made for itself; slots and publications named in the settings are
    /// left alone. A slot that is in use is not dropped.
    /// </summary>
    /// <returns>What could not be dropped; null when all was.</returns>
    public static async Task<string> DropOwnAsync(Guid triggerId, DatabaseTriggerConfig config, string connectionString, bool allowPrivate, CancellationToken cancellationToken)
    {
        if (config.Slot != null && config.Publication != null)
            return null;

        var builder = await CheckConnectionStringAsync(connectionString, allowPrivate, cancellationToken);

        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await OpenAsync(connection, cancellationToken);

        try
        {
            if (config.Slot == null)
            {
                await using var drop = new NpgsqlCommand("SELECT pg_drop_replication_slot(slot_name) FROM pg_replication_slots WHERE slot_name = @name AND NOT active", connection);
                drop.Parameters.AddWithValue("name", config.SlotFor(triggerId));
                await drop.ExecuteNonQueryAsync(cancellationToken);
            }

            if (config.Publication == null)
            {
                await using var drop = new NpgsqlCommand($"DROP PUBLICATION IF EXISTS {Quote(config.PublicationFor(triggerId))}", connection);
                await drop.ExecuteNonQueryAsync(cancellationToken);
            }
        }
        catch (PostgresException ex)
        {
            return ex.MessageText;
        }

        return null;
    }
}
