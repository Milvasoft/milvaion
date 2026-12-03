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

        // first < second by id, but second is stored first: a scan of the table meets it first.
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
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

        (await WaitForConditionAsync(async () => await CountWaitingForAsync(passPid) > 0, timeout: TimeSpan.FromSeconds(10), pollInterval: TimeSpan.FromMilliseconds(50))).Should().BeTrue("the signal waits for the first run");

        // NOWAIT: a signal that took the second run while it waits for the first would deadlock with the pass here.
        var lockSecond = async () => await LockAsync(pass, second, noWait: true);
        await lockSecond.Should().NotThrowAsync<PostgresException>("the signal must not hold the second run while it waits for the first");

        await transaction.CommitAsync();

        var marked = async () => await signal;
        await marked.Should().NotThrowAsync();

        (await GetDbContext().WorkflowRuns.AsNoTracking().CountAsync(r => (r.Id == first || r.Id == second) && r.NextEvaluationAt != null)).Should().Be(2);
    }

    private static async Task LockAsync(NpgsqlConnection connection, Guid runId, bool noWait = false)
    {
        await using var command = new NpgsqlCommand($"""SELECT "Id" FROM "WorkflowRuns" WHERE "Id" = @id FOR NO KEY UPDATE{(noWait ? " NOWAIT" : "")}""", connection);
        command.Parameters.AddWithValue("id", runId);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<int> CountWaitingForAsync(int pid)
        => await GetDbContext().Database.SqlQuery<int>($"""SELECT COUNT(*)::int AS "Value" FROM pg_stat_activity WHERE {pid} = ANY(pg_blocking_pids(pid))""").SingleAsync();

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
