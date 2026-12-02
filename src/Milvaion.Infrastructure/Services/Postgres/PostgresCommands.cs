using Npgsql;

namespace Milvaion.Infrastructure.Services.Postgres;

/// <summary>
/// Runs single parameterized statements on pooled connections.
/// </summary>
internal static class PostgresCommands
{
    public static NpgsqlCommand Command(this NpgsqlDataSource dataSource, string sql, params ReadOnlySpan<(string Name, object Value)> parameters)
    {
        var command = dataSource.CreateCommand(sql);

        AddParameters(command.Parameters, parameters);

        return command;
    }

    public static NpgsqlCommand Command(this NpgsqlConnection connection, string sql, params ReadOnlySpan<(string Name, object Value)> parameters)
    {
        var command = new NpgsqlCommand(sql, connection);

        AddParameters(command.Parameters, parameters);

        return command;
    }

    public static async Task<int> ExecuteAsync(this NpgsqlDataSource dataSource, string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await using var command = dataSource.Command(sql, parameters);

        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public static async Task<T> ScalarAsync<T>(this NpgsqlDataSource dataSource, string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await using var command = dataSource.Command(sql, parameters);

        return await command.ExecuteScalarAsync(cancellationToken) is T value ? value : default;
    }

    public static async Task<List<T>> QueryAsync<T>(this NpgsqlDataSource dataSource, string sql, Func<NpgsqlDataReader, T> map, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await using var command = dataSource.Command(sql, parameters);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        var rows = new List<T>();

        while (await reader.ReadAsync(cancellationToken))
            rows.Add(map(reader));

        return rows;
    }

    /// <summary>
    /// Runs <paramref name="work"/> in a transaction that holds an advisory lock, so only one instance is in it at a time.
    /// </summary>
    public static async Task<T> InLockedTransactionAsync<T>(this NpgsqlDataSource dataSource, string lockName, Func<NpgsqlConnection, Task<T>> work, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using (var command = connection.Command("SELECT pg_advisory_xact_lock(hashtextextended(@name, 0))", ("name", lockName)))
            await command.ExecuteNonQueryAsync(cancellationToken);

        var result = await work(connection);

        await transaction.CommitAsync(cancellationToken);

        return result;
    }

    private static void AddParameters(NpgsqlParameterCollection target, ReadOnlySpan<(string Name, object Value)> parameters)
    {
        foreach (var (name, value) in parameters)
            target.AddWithValue(name, value ?? DBNull.Value);
    }
}
