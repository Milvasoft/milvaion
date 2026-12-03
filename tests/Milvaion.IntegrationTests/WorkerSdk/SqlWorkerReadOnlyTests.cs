using Dapper;
using FluentAssertions;
using Npgsql;
using SqlWorker.Options;
using SqlWorker.Services;
using Testcontainers.PostgreSql;

namespace Milvaion.IntegrationTests.WorkerSdk;

/// <summary>
/// MLV-WRK-01: a read-only SqlWorker connection is kept read-only by PostgreSQL itself, not only by the text check.
/// </summary>
[Trait("Worker SDK Integration Tests", "SqlWorker read-only connections on a real PostgreSQL.")]
public class SqlWorkerReadOnlyTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder("postgres:16-alpine").WithCleanUp(true).Build();

    public async Task InitializeAsync()
    {
        await _db.StartAsync();

        await using var connection = new NpgsqlConnection(_db.GetConnectionString());
        await connection.ExecuteAsync("CREATE TABLE t (id int); INSERT INTO t VALUES (1), (2);");
    }

    public Task DisposeAsync() => _db.DisposeAsync().AsTask();

    private SqlConnectionConfig ReadOnlyConfig() => new() { ReadOnly = true, Provider = SqlProviderType.PostgreSql, ConnectionString = _db.GetConnectionString() };

    [Fact]
    public async Task ReadOnlyConnection_ShouldRefuseWrites_EvenWhenTheTextCheckIsBypassed()
    {
        await using var connection = new NpgsqlConnection(SqlStatementGuard.BuildConnectionString(ReadOnlyConfig()));

        // The session's own default; a statement the text check missed would hit this
        var act = () => connection.ExecuteAsync("DELETE FROM t");

        await act.Should().ThrowAsync<PostgresException>().Where(e => e.SqlState == "25006"); // read_only_sql_transaction

        await using var check = new NpgsqlConnection(_db.GetConnectionString());
        (await check.ExecuteScalarAsync<long>("SELECT count(*) FROM t")).Should().Be(2);
    }

    [Fact]
    public async Task ReadOnlyTransaction_ShouldReadAndThenRollBack()
    {
        await using var connection = new NpgsqlConnection(SqlStatementGuard.BuildConnectionString(ReadOnlyConfig()));
        await connection.OpenAsync();

        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync("SET TRANSACTION READ ONLY", transaction: transaction);

        (await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM t", transaction: transaction)).Should().Be(2);

        var escape = () => connection.ExecuteAsync("SET TRANSACTION READ WRITE", transaction: transaction);

        await escape.Should().ThrowAsync<PostgresException>();

        await transaction.RollbackAsync();
    }

    [Fact]
    public async Task WritableConnection_ShouldStillWrite()
    {
        var config = ReadOnlyConfig();
        config.ReadOnly = false;

        await using var connection = new NpgsqlConnection(SqlStatementGuard.BuildConnectionString(config));

        (await connection.ExecuteAsync("INSERT INTO t VALUES (3)")).Should().Be(1);
    }
}
