using Dapper;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Npgsql;

namespace Milvaion.ChaosTests.Infrastructure;

/// <summary>
/// An occurrence as the API stored it.
/// </summary>
public sealed class OccurrenceRow
{
    public Guid Id { get; set; }
    public Guid JobId { get; set; }
    public int Status { get; set; }
    public string Exception { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? StartTime { get; set; }
    public DateTime? EndTime { get; set; }
    public Guid? WorkflowRunId { get; set; }

    public JobOccurrenceStatus State => (JobOccurrenceStatus)Status;

    public override string ToString() => $"{Id} {State} {Exception}";
}

/// <summary>
/// Reads what the API wrote, straight from PostgreSQL. A fresh connection per call, so it works again right after the
/// database comes back.
/// </summary>
public sealed class ChaosDatabase(string connectionString) : IAsyncDisposable
{
    private readonly NpgsqlDataSource _dataSource = NpgsqlDataSource.Create($"{connectionString};Pooling=false;Timeout=5;Command Timeout=30");

    private const string _occurrenceColumns = """ "Id", "JobId", "Status", "Exception", "CreatedAt", "StartTime", "EndTime", "WorkflowRunId" """;

    public async Task<List<OccurrenceRow>> OccurrencesOfJobsAsync(IReadOnlyCollection<Guid> jobIds)
    {
        await using var connection = await _dataSource.OpenConnectionAsync();

        return [.. await connection.QueryAsync<OccurrenceRow>($"""SELECT {_occurrenceColumns} FROM "JobOccurrences" WHERE "JobId" = ANY(@ids)""", new { ids = jobIds.ToArray() })];
    }

    public async Task<OccurrenceRow> OccurrenceAsync(Guid id)
    {
        await using var connection = await _dataSource.OpenConnectionAsync();

        return await connection.QuerySingleOrDefaultAsync<OccurrenceRow>($"""SELECT {_occurrenceColumns} FROM "JobOccurrences" WHERE "Id" = @id""", new { id });
    }

    public async Task<List<OccurrenceRow>> OccurrencesOfRunAsync(Guid runId)
    {
        await using var connection = await _dataSource.OpenConnectionAsync();

        return [.. await connection.QueryAsync<OccurrenceRow>($"""SELECT {_occurrenceColumns} FROM "JobOccurrences" WHERE "WorkflowRunId" = @runId""", new { runId })];
    }

    public async Task<List<(string Category, string Message)>> LogsAsync(Guid occurrenceId)
    {
        await using var connection = await _dataSource.OpenConnectionAsync();

        var rows = await connection.QueryAsync<(string, string)>("""SELECT "Category", "Message" FROM "JobOccurrenceLogs" WHERE "OccurrenceId" = @occurrenceId ORDER BY "Timestamp" """, new { occurrenceId });

        return [.. rows];
    }

    public async Task<(int RetryCount, string Exception)?> FailedOccurrenceAsync(Guid occurrenceId)
    {
        await using var connection = await _dataSource.OpenConnectionAsync();

        var rows = (await connection.QueryAsync<(int, string)>("""SELECT "RetryCount", "Exception" FROM "FailedOccurrences" WHERE "OccurrenceId" = @occurrenceId""", new { occurrenceId })).ToList();

        return rows.Count == 0 ? null : rows[0];
    }

    public async Task<int> FailedOccurrenceCountAsync(Guid occurrenceId)
    {
        await using var connection = await _dataSource.OpenConnectionAsync();

        return await connection.ExecuteScalarAsync<int>("""SELECT count(*) FROM "FailedOccurrences" WHERE "OccurrenceId" = @occurrenceId""", new { occurrenceId });
    }

    public async Task<int> WorkflowRunStatusAsync(Guid runId)
    {
        await using var connection = await _dataSource.OpenConnectionAsync();

        return await connection.ExecuteScalarAsync<int>("""SELECT "Status" FROM "WorkflowRuns" WHERE "Id" = @runId""", new { runId });
    }

    public async Task<int> PermissionIdAsync(string group, string name)
    {
        await using var connection = await _dataSource.OpenConnectionAsync();

        return await connection.ExecuteScalarAsync<int>("""SELECT "Id" FROM "Permissions" WHERE "Name" = @full OR ("PermissionGroup" = @group AND "Name" = @name) LIMIT 1""", new { group, name, full = $"{group}.{name}" });
    }

    public async Task<T> ScalarAsync<T>(string sql, object parameters = null)
    {
        await using var connection = await _dataSource.OpenConnectionAsync();

        return await connection.ExecuteScalarAsync<T>(sql, parameters);
    }

    public async Task<int> ExecuteAsync(string sql, object parameters = null)
    {
        await using var connection = await _dataSource.OpenConnectionAsync();

        return await connection.ExecuteAsync(sql, parameters);
    }

    public ValueTask DisposeAsync() => _dataSource.DisposeAsync();
}
