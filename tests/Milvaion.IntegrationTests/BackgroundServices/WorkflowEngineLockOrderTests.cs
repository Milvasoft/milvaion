using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Interfaces.Workflows;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Npgsql;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.BackgroundServices;

/// <summary>
/// Writers of several workflow runs lock them in the order of their ids, the order an engine pass locks its claimed runs
/// in. A writer that locked them in the order of the table instead would deadlock with a pass.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class WorkflowEngineLockOrderTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : BackgroundServiceTestBase(factory, output)
{
    [Fact]
    public async Task RunsChanged_WhileAPassHoldsTheFirstRun_ShouldWaitForIt_NotDeadlock()
    {
        await InitializeAsync();

        // first < second in the order of the database (two ids made in one millisecond are not ordered), but second is
        // stored first: a scan of the table meets it first.
        var ids = new[] { Guid.CreateVersion7(), Guid.CreateVersion7() }.OrderBy(id => id.ToString(), StringComparer.Ordinal).ToArray();
        var first = ids[0];
        var second = ids[1];
        var workflow = await SeedWorkflowAsync();

        // Pending until tomorrow: no engine of another test sweeps or claims them while this one holds them.
        await InsertRunAsync(workflow, second);
        await InsertRunAsync(workflow, first);

        // A pass locks its runs in the order of their ids: it holds the first and is about to take the second.
        await using var pass = new NpgsqlConnection(_factory.GetConnectionString());
        await pass.OpenAsync();

        // With statistics of a small table, the planner reads it in storage order rather than through the index.
        await using (var analyze = new NpgsqlCommand("""ANALYZE "WorkflowRuns" """, pass))
            await analyze.ExecuteNonQueryAsync();

        await using var transaction = await pass.BeginTransactionAsync();
        await LockAsync(pass, first);

        int passPid;

        await using (var pid = new NpgsqlCommand("SELECT pg_backend_pid()", pass))
            passPid = (int)(await pid.ExecuteScalarAsync())!;

        var signal = Task.Run(() => _serviceProvider.GetRequiredService<IWorkflowEngineSignal>().RunsChangedAsync([second, first]));

        // The signal's statement, waiting for the pass.
        int? signalPid = null;

        (await WaitForConditionAsync(async () => (signalPid = await FindWaiterAsync(passPid)) != null, timeout: TimeSpan.FromSeconds(10), pollInterval: TimeSpan.FromMilliseconds(50))).Should().BeTrue("the signal waits for the first run");

        // A signal that took the second run while it waits for the first would deadlock with the pass when it takes it.
        (await HoldsAsync(signalPid.Value, second)).Should().BeFalse("the signal must not hold the second run while it waits for the first");

        await LockAsync(pass, second);
        await transaction.CommitAsync();

        var marked = async () => await signal;
        await marked.Should().NotThrowAsync();

        // Marked, or already claimed by an engine because it was marked.
        (await GetDbContext().WorkflowRuns.AsNoTracking().CountAsync(r => (r.Id == first || r.Id == second) && (r.NextEvaluationAt != null || r.EvaluatedAt != null || r.ClaimedBy != null))).Should().Be(2);
    }

    private static async Task LockAsync(NpgsqlConnection connection, Guid runId)
    {
        await using var command = new NpgsqlCommand("""SELECT "Id" FROM "WorkflowRuns" WHERE "Id" = @id FOR NO KEY UPDATE""", connection);
        command.Parameters.AddWithValue("id", runId);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<int?> FindWaiterAsync(int pid)
        => (await GetDbContext().Database.SqlQuery<int>($"""SELECT pid AS "Value" FROM pg_stat_activity WHERE {pid} = ANY(pg_blocking_pids(pid)) AND query LIKE '%NextEvaluationAt%'""").ToListAsync()).Cast<int?>().FirstOrDefault();

    /// <summary>
    /// Whether the backend holds a lock on the row: the row's locker is its transaction.
    /// </summary>
    private async Task<bool> HoldsAsync(int pid, Guid runId)
        => await GetDbContext().Database.SqlQuery<int>($"""
            SELECT COUNT(*)::int AS "Value"
            FROM "WorkflowRuns" r, pg_stat_activity a
            WHERE r."Id" = {runId} AND a.pid = {pid} AND a.backend_xid IS NOT NULL
              AND r.xmax::text = a.backend_xid::text
            """).SingleAsync() > 0;

    private async Task<Workflow> SeedWorkflowAsync()
    {
        var job = await SeedScheduledJobAsync($"LockJob_{Guid.CreateVersion7():N}");
        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            Name = $"Lock_{Guid.CreateVersion7():N}",
            IsActive = true,
            Definition = new WorkflowDefinition
            {
                SchemaVersion = WorkflowDefinition.CurrentSchemaVersion,
                Steps = [new WorkflowStepDefinition { Id = Guid.CreateVersion7(), Key = "a", StepName = "A", NodeType = WorkflowNodeType.Task, JobId = job.Id }],
                Edges = []
            }
        };

        var db = GetDbContext();
        db.Workflows.Add(workflow);
        await db.SaveChangesAsync();

        return workflow;
    }

    private async Task InsertRunAsync(Workflow workflow, Guid id)
    {
        var db = GetDbContext();
        db.WorkflowRuns.Add(new WorkflowRun { Id = id, ProjectId = workflow.ProjectId, WorkflowId = workflow.Id, WorkflowVersion = 1, CorrelationId = Guid.CreateVersion7(), Status = WorkflowStatus.Pending, ScheduledAt = DateTime.UtcNow.AddDays(1), CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
    }
}
