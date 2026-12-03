using FluentAssertions;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Utils;
using Xunit.Abstractions;

namespace Milvaion.ChaosTests.Infrastructure;

/// <summary>
/// Shared steps of the chaos tests. Every test brings the stack back to one healthy API instance and no workers before it
/// starts, and kills its own workers when it ends, so a failed test does not leave a fault behind for the next one.
/// </summary>
[Trait("Category", "Chaos")]
public abstract class ChaosTestBase(ChaosStack stack, ITestOutputHelper output) : IAsyncLifetime
{
    protected ChaosStack Stack { get; } = stack;

    protected ITestOutputHelper Output { get; } = output;

    protected MilvaionClient Api => Stack.Client;

    protected ChaosDatabase Db => Stack.Database;

    protected LedgerReader Ledger => Stack.Ledger;

    /// <summary>
    /// How long any single outcome may take. Generous, because CI machines are slow and a restart includes the API's startup.
    /// </summary>
    protected static readonly TimeSpan Outcome = TimeSpan.FromSeconds(180);

    public virtual async Task InitializeAsync()
    {
        Stack.KillAllWorkers();

        // A test may have left a second instance running or the first one dead.
        foreach (var index in new[] { 1, 2 })
            Stack.KillApi(index);

        await EnsureContainersRunningAsync();
        await Stack.StartApiAsync(0);

        Output.WriteLine($"Run directory: {Stack.RunDirectory}");
    }

    public virtual Task DisposeAsync()
    {
        Stack.KillAllWorkers();

        return Task.CompletedTask;
    }

    private async Task EnsureContainersRunningAsync()
    {
        foreach (var container in new DotNet.Testcontainers.Containers.IContainer[] { Stack.Postgres, Stack.Redis, Stack.RabbitMq })
        {
            if (container == null)
                continue;

            if (container.State == DotNet.Testcontainers.Containers.TestcontainersStates.Paused)
                await container.UnpauseAsync();
            else if (container.State != DotNet.Testcontainers.Containers.TestcontainersStates.Running)
                await container.StartAsync();
        }
    }

    /// <summary>
    /// A worker id of its own per test, so its queues are not shared with another test.
    /// </summary>
    protected static string NewWorkerId(string prefix = "chaos") => $"{prefix}-{Guid.NewGuid().ToString("N")[..8]}";

    protected async Task<OccurrenceRow> WaitForStatusAsync(Guid occurrenceId, params JobOccurrenceStatus[] statuses)
    {
        OccurrenceRow row = null;

        await Wait.UntilAsync(async () =>
        {
            row = await Db.OccurrenceAsync(occurrenceId);

            return row != null && statuses.Contains(row.State);
        }, Outcome, () => $"occurrence {occurrenceId} to reach {string.Join(" or ", statuses)} (last seen: {row?.State.ToString() ?? "missing"} {row?.Exception})");

        return row;
    }

    /// <summary>
    /// Logs reach the database in batches, after the status that ends the occurrence: waits until the expected ones are
    /// there. A log that never arrives fails the test.
    /// </summary>
    protected async Task<List<(string Category, string Message)>> WaitForLogsAsync(Guid occurrenceId, Func<List<(string Category, string Message)>, bool> complete, string what)
    {
        List<(string Category, string Message)> logs = [];

        await Wait.UntilAsync(async () => complete(logs = await Db.LogsAsync(occurrenceId)), TimeSpan.FromSeconds(60),
                              () => $"{what} of occurrence {occurrenceId} (has {logs.Count} log lines: {string.Join(" | ", logs.TakeLast(5).Select(l => l.Message))})");

        return logs;
    }

    protected Task WaitForLedgerStartsAsync(Guid occurrenceId, int count)
        => Wait.UntilAsync(() => Ledger.Starts(occurrenceId) >= count, Outcome, () => $"{count} start(s) of the body of {occurrenceId} (seen {Ledger.Starts(occurrenceId)})");

    /// <summary>
    /// Waits until every occurrence of the jobs is final and returns them.
    /// </summary>
    protected async Task<List<OccurrenceRow>> WaitForAllFinalAsync(IReadOnlyCollection<Guid> jobIds, int expectedOccurrences, TimeSpan? timeout = null)
    {
        List<OccurrenceRow> rows = [];

        try
        {
            await Wait.UntilAsync(async () =>
            {
                rows = await Db.OccurrencesOfJobsAsync(jobIds);

                return rows.Count >= expectedOccurrences && rows.All(r => r.State.IsFinalStatus());
            }, timeout ?? Outcome, () => $"{expectedOccurrences} final occurrences (have {rows.Count}: {string.Join(", ", rows.GroupBy(r => r.State).Select(g => $"{g.Key}={g.Count()}"))})", interval: TimeSpan.FromSeconds(1));
        }
        catch (TimeoutException)
        {
            await DescribeAsync(rows.Where(r => !r.State.IsFinalStatus()).Take(5));

            throw;
        }

        return rows;
    }

    /// <summary>
    /// Writes what is known about occurrences that did not end as expected, for the test output.
    /// </summary>
    protected async Task DescribeAsync(IEnumerable<OccurrenceRow> occurrences)
    {
        foreach (var occurrence in occurrences)
        {
            Output.WriteLine($"--- {occurrence.Id} {occurrence.State} created {occurrence.CreatedAt:O} start {occurrence.StartTime:O} end {occurrence.EndTime:O}");
            Output.WriteLine($"    status changes: {await Db.ScalarAsync<string>("SELECT \"StatusChangeLogs\"::text FROM \"JobOccurrences\" WHERE \"Id\" = @id", new { id = occurrence.Id })}");

            foreach (var entry in Ledger.Of(occurrence.Id))
                Output.WriteLine($"    ledger {entry.Kind} pid {entry.ProcessId} at {entry.At:O}");

            foreach (var (category, message) in (await Db.LogsAsync(occurrence.Id)).TakeLast(8))
                Output.WriteLine($"    log [{category}] {message}");
        }
    }

    /// <summary>
    /// The core guarantee for a set of occurrences that should each have completed: every body finished exactly once and
    /// no two attempts of one occurrence overlapped.
    /// </summary>
    protected void AssertEachBodyFinishedExactlyOnce(IReadOnlyCollection<OccurrenceRow> occurrences)
    {
        var ids = occurrences.Select(o => o.Id).ToHashSet();
        var entries = Ledger.ReadAll().Where(e => ids.Contains(e.OccurrenceId)).ToList();
        var finishes = entries.Where(e => e.IsFinish).GroupBy(e => e.OccurrenceId).ToDictionary(g => g.Key, g => g.Count());

        var missing = ids.Where(id => !finishes.ContainsKey(id)).ToList();
        var duplicated = finishes.Where(f => f.Value > 1).Select(f => f.Key).ToList();
        var concurrent = LedgerReader.ConcurrentExecutions(entries, Stack.ProcessEnds);

        Output.WriteLine($"{ids.Count} occurrences, {entries.Count(e => e.IsStart)} body starts, {entries.Count(e => e.IsFinish)} finishes, {missing.Count} never finished, {duplicated.Count} finished twice, {concurrent.Count} ran concurrently");

        missing.Should().BeEmpty("every occurrence's body must run to the end (no lost work)");
        duplicated.Should().BeEmpty("no occurrence's body may complete twice");
        concurrent.Should().BeEmpty("no occurrence may run in two places at once");
    }
}
