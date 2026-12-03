using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.IntegrationTests.TestBase;
using Npgsql;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.Services;

/// <summary>
/// The counters of the PostgreSQL stats store are locked in the order of their names: a status change moves two counters
/// in one transaction in that order, so a writer that took them in the order of the table would deadlock with it. That is
/// how the database reset of the tests deadlocked with the status tracker of the host.
/// </summary>
[Collection(nameof(PostgresTestCollection))]
public class PostgresStatsStoreLockOrderTests(PostgresWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    [Fact]
    public async Task Reset_WhileAStatusChangeHoldsTheFirstCounter_ShouldNotHoldTheSecond()
    {
        await InitializeAsync();

        // "Completed" < "Running" by name, but "Running" is stored first: a scan of the table meets it first.
        await using var change = new NpgsqlConnection(_factory.GetConnectionString());
        await change.OpenAsync();
        await ExecuteAsync(change, """DELETE FROM "CoordinationCounters" """);
        await ExecuteAsync(change, """INSERT INTO "CoordinationCounters" ("Name", "Value") VALUES ('Running', 1)""");
        await ExecuteAsync(change, """INSERT INTO "CoordinationCounters" ("Name", "Value") VALUES ('Completed', 1)""");
        await ExecuteAsync(change, """ANALYZE "CoordinationCounters" """);

        // A status change Running -> Completed has taken "Completed" and is about to take "Running".
        await using var transaction = await change.BeginTransactionAsync();
        await ExecuteAsync(change, """UPDATE "CoordinationCounters" SET "Value" = "Value" + 1 WHERE "Name" = 'Completed'""");

        int changePid;

        await using (var pid = new NpgsqlCommand("SELECT pg_backend_pid()", change))
            changePid = (int)(await pid.ExecuteScalarAsync())!;

        var reset = Task.Run(() => _serviceProvider.GetRequiredService<IStatsStore>().ResetCountersAsync());

        int? resetPid = null;

        for (var i = 0; i < 200 && (resetPid = await FindWaiterAsync(changePid)) == null; i++)
            await Task.Delay(50);

        resetPid.Should().NotBeNull("the reset waits for the change");

        (await HoldsAsync(resetPid.Value, "Running")).Should().BeFalse("the reset must not hold the second counter while it waits for the first");

        await ExecuteAsync(change, """UPDATE "CoordinationCounters" SET "Value" = "Value" - 1 WHERE "Name" = 'Running'""");
        await transaction.CommitAsync();

        await reset;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<int?> FindWaiterAsync(int pid)
        => (await GetDbContext().Database.SqlQuery<int>($"""SELECT pid AS "Value" FROM pg_stat_activity WHERE {pid} = ANY(pg_blocking_pids(pid)) AND query LIKE '%CoordinationCounters%'""").ToListAsync()).Cast<int?>().FirstOrDefault();

    private async Task<bool> HoldsAsync(int pid, string name)
        => await GetDbContext().Database.SqlQuery<int>($"""
            SELECT COUNT(*)::int AS "Value"
            FROM "CoordinationCounters" c, pg_stat_activity a
            WHERE c."Name" = {name} AND a.pid = {pid} AND a.backend_xid IS NOT NULL AND c.xmax::text = a.backend_xid::text
            """).SingleAsync() > 0;
}
