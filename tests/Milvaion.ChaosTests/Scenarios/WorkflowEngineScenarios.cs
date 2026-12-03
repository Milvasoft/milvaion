using FluentAssertions;
using Milvaion.ChaosTests.Infrastructure;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Xunit.Abstractions;

namespace Milvaion.ChaosTests.Scenarios;

/// <summary>
/// The workflow engine runs inside the API. It is killed while a run is between steps.
/// </summary>
public abstract class WorkflowEngineScenarios(ChaosStack stack, ITestOutputHelper output) : ChaosTestBase(stack, output)
{
    [Fact]
    public async Task EngineKilledWhileAStepRuns_RunResumesAtTheRightStepWithoutRerunningFinishedOnes()
    {
        var workerId = NewWorkerId();

        await Stack.StartWorkerAsync(workerId);

        var first = await Api.CreateJobAsync(workerId, "ChaosJob", new { durationMs = 1000, tickMs = 250 }, displayName: "chaos step first");
        var second = await Api.CreateJobAsync(workerId, "ChaosJob", new { durationMs = 12000, tickMs = 500 }, displayName: "chaos step second");
        var third = await Api.CreateJobAsync(workerId, "ChaosJob", new { durationMs = 1000, tickMs = 250 }, displayName: "chaos step third");

        var workflowId = await Api.CreateWorkflowAsync(new
        {
            name = $"chaos workflow {Guid.NewGuid():N}",
            isActive = true,
            steps = new object[]
            {
                new { tempId = "a", key = "first", stepName = "First", jobId = first, order = 1 },
                new { tempId = "b", key = "second", stepName = "Second", jobId = second, order = 2 },
                new { tempId = "c", key = "third", stepName = "Third", jobId = third, order = 3 },
            },
            edges = new object[]
            {
                new { tempId = "ab", sourceTempId = "a", targetTempId = "b", order = 1 },
                new { tempId = "bc", sourceTempId = "b", targetTempId = "c", order = 2 },
            },
        });

        var runId = await Api.TriggerWorkflowAsync(workflowId);

        // The first step finished and the second one is running: kill the engine between the two.
        OccurrenceRow secondStep = null;

        await Wait.UntilAsync(async () =>
        {
            secondStep = (await Db.OccurrencesOfRunAsync(runId)).FirstOrDefault(o => o.JobId == second);

            return secondStep != null && Ledger.Starts(secondStep.Id) >= 1;
        }, Outcome, () => "the second step to start");

        Stack.KillApi(0);
        await Task.Delay(TimeSpan.FromSeconds(3));
        await Stack.StartApiAsync(0);

        await Wait.UntilAsync(async () => (WorkflowStatus)await Db.WorkflowRunStatusAsync(runId) is WorkflowStatus.Completed or WorkflowStatus.Failed or WorkflowStatus.PartiallyCompleted or WorkflowStatus.Cancelled,
                              Outcome, () => "the run to end");

        ((WorkflowStatus)await Db.WorkflowRunStatusAsync(runId)).Should().Be(WorkflowStatus.Completed);

        var occurrences = await Db.OccurrencesOfRunAsync(runId);

        occurrences.Should().HaveCount(3, "one occurrence per step: the finished step is not dispatched again, the running one is not dispatched twice");
        occurrences.Select(o => o.JobId).Should().BeEquivalentTo([first, second, third]);
        occurrences.Should().OnlyContain(o => o.State == JobOccurrenceStatus.Completed);

        // The step that ran through the crash finished on its worker and its result was taken over by the restarted engine.
        Ledger.Starts(occurrences.Single(o => o.JobId == second).Id).Should().Be(1, "the running step kept running on its worker and was not started again");

        AssertEachBodyFinishedExactlyOnce(occurrences);

        // The third step only started after the second one finished.
        var secondFinish = Ledger.Of(occurrences.Single(o => o.JobId == second).Id).Single(e => e.IsFinish).At;
        var thirdStart = Ledger.Of(occurrences.Single(o => o.JobId == third).Id).Single(e => e.IsStart).At;

        thirdStart.Should().BeAfter(secondFinish);
    }
}

[Collection(RabbitRedisCollection.Name)]
public sealed class WorkflowEngine_RabbitRedis(RabbitRedisStack stack, ITestOutputHelper output) : WorkflowEngineScenarios(stack, output);

[Collection(PostgresOnlyCollection.Name)]
public sealed class WorkflowEngine_PostgresOnly(PostgresOnlyStack stack, ITestOutputHelper output) : WorkflowEngineScenarios(stack, output);
