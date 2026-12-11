using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Infrastructure.Services.Triggers;
using Milvaion.Infrastructure.Services.Triggers.Sources;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using System.Net;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.Triggers;

/// <summary>
/// One check of a polling trigger: what is fired for, what the watermark is used up by, and what an unreachable or odd
/// source does to the trigger.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class EventTriggerCheckerTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : EventTriggerTestBase(factory, output)
{
    private const string _versionKey = "{{ input.response.body.version }}";

    private async Task<WorkflowTrigger> SeedHttpTriggerAsync(PollingTriggerConfig config = null, Action<WorkflowTrigger> change = null)
        => await SeedTriggerAsync(await SeedWorkflowAsync(), WorkflowTriggerKind.Polling, config ?? HttpPolling(_versionKey), change);

    private async Task<DateTime> CheckAsync(WorkflowTrigger trigger, EventTriggerChecker checker = null, string instance = Instance)
        => await (checker ?? NewChecker()).CheckAsync(await ReloadAsync(trigger.Id), instance, CancellationToken.None);

    #region HTTP polling

    [Fact]
    public async Task FirstCheck_WithNoWatermark_ShouldFire_AndRememberTheValue()
    {
        await InitializeAsync();

        var trigger = await SeedHttpTriggerAsync();
        Http.Answer("""{"version":"1.0"}""");

        var due = await CheckAsync(trigger);

        due.Should().Be(Start.UtcDateTime.AddSeconds(30), "it is due again after its interval");

        var run = (await RunsOfAsync(trigger.Id)).Should().ContainSingle().Subject;
        JsonNode.Parse(run.Input)!["response"]!["body"]!["version"]!.GetValue<string>().Should().Be("1.0");

        var stored = await ReloadAsync(trigger.Id);
        stored.Watermark.Should().Be("\"1.0\"");
        stored.FireCount.Should().Be(1);
        stored.LastError.Should().BeNull();
        stored.LastCheckedAt.Should().Be(Start.UtcDateTime);
    }

    [Fact]
    public async Task SameValueTwice_ShouldFireOnce_AndANewValueFiresAgain()
    {
        await InitializeAsync();

        var trigger = await SeedHttpTriggerAsync();
        var checker = NewChecker();

        Http.Answer("""{"version":"1"}""");
        await CheckAsync(trigger, checker);
        await CheckAsync(trigger, checker);
        await CheckAsync(trigger, checker);

        (await RunsOfAsync(trigger.Id)).Should().HaveCount(1);
        Http.Calls.Should().Be(3, "it looked each time");

        Http.Answer("""{"version":"2"}""");
        await CheckAsync(trigger, checker);

        (await RunsOfAsync(trigger.Id)).Should().HaveCount(2);
        (await ReloadAsync(trigger.Id)).Watermark.Should().Be("\"2\"");
    }

    [Fact]
    public async Task ValueThatGoesBackToAnEarlierOne_ShouldFireAgain_BecauseOnlyTheLastValueIsKept()
    {
        await InitializeAsync();

        var trigger = await SeedHttpTriggerAsync();

        foreach (var version in new[] { "1", "2", "1" })
        {
            Http.Answer($$"""{"version":"{{version}}"}""");
            await CheckAsync(trigger);
        }

        (await RunsOfAsync(trigger.Id)).Should().HaveCount(3);
    }

    [Fact]
    public async Task WithoutADedupeKey_EveryCheckWhoseConditionIsTrueShouldFire()
    {
        await InitializeAsync();

        var trigger = await SeedHttpTriggerAsync(HttpPolling());
        Http.Answer("""{"ok":true}""");

        await CheckAsync(trigger);
        await CheckAsync(trigger);

        (await RunsOfAsync(trigger.Id)).Should().HaveCount(2);
        (await ReloadAsync(trigger.Id)).Watermark.Should().BeNull("there is no value to keep");
    }

    [Fact]
    public async Task Watermark_ShouldNotAdvance_WhenTheRunCouldNotBeStarted_AndTheValueIsTriedAgain()
    {
        await InitializeAsync();

        var trigger = await SeedHttpTriggerAsync(change: t => t.RateLimitPerMinute = 1);
        var store = NewStore();
        var checker = NewChecker(store);

        Http.Answer("""{"version":"1"}""");
        await CheckAsync(trigger, checker);

        Http.Answer("""{"version":"2"}""");
        await CheckAsync(trigger, checker);

        (await RunsOfAsync(trigger.Id)).Should().HaveCount(1, "the second value ran into the rate limit");

        var limited = await ReloadAsync(trigger.Id);
        limited.Watermark.Should().Be("\"1\"", "value 2 is not used up");
        limited.LastError.Should().Contain("as many as it may");

        Clock.Advance(TimeSpan.FromMinutes(2));
        await CheckAsync(trigger, checker);

        (await RunsOfAsync(trigger.Id)).Should().HaveCount(2, "it is tried again, and now goes through");

        var done = await ReloadAsync(trigger.Id);
        done.Watermark.Should().Be("\"2\"");
        done.LastError.Should().BeNull("a good check clears the last error");
    }

    [Fact]
    public async Task ConditionThatIsFalse_ShouldStartNoRun_AndNotBeAnError()
    {
        await InitializeAsync();

        var trigger = await SeedHttpTriggerAsync(HttpPolling(_versionKey, "{{ input.response.status == 200 }}"));
        Http.Answer("""{"error":"down"}""", HttpStatusCode.ServiceUnavailable);

        var due = await CheckAsync(trigger);

        (await RunsOfAsync(trigger.Id)).Should().BeEmpty();
        due.Should().Be(Start.UtcDateTime.AddSeconds(30));

        var stored = await ReloadAsync(trigger.Id);
        stored.LastError.Should().BeNull();
        stored.LastCheckedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task ConditionThatMatchesNothingEver_ShouldNotFire_OnAnyCheck()
    {
        await InitializeAsync();

        var trigger = await SeedHttpTriggerAsync(HttpPolling(null, "{{ input.response.body.items.length > 0 }}"));
        Http.Answer("""{"items":[]}""");

        for (var i = 0; i < 3; i++)
            await CheckAsync(trigger);

        (await RunsOfAsync(trigger.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task ConditionThatCannotBeEvaluated_ShouldBeTheLastError_AndTheValueTriedAgain()
    {
        await InitializeAsync();

        var trigger = await SeedHttpTriggerAsync(HttpPolling(_versionKey, "{{ input.response.status }}"));
        Http.Answer("""{"version":"1"}""");

        await CheckAsync(trigger);

        (await RunsOfAsync(trigger.Id)).Should().BeEmpty();

        var stored = await ReloadAsync(trigger.Id);
        stored.LastError.Should().Contain("not true or false");
        stored.Watermark.Should().BeNull("the value was not handled");
    }

    [Fact]
    public async Task ADedupeKeyThatCannotBeEvaluated_ShouldBeTheLastError_NotACrash()
    {
        await InitializeAsync();

        var trigger = await SeedHttpTriggerAsync(HttpPolling("{{ input.response.body.version.nope.deeper() }}"));
        Http.Answer("""{"version":"1"}""");

        var act = () => CheckAsync(trigger);

        await act.Should().NotThrowAsync();
        (await RunsOfAsync(trigger.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task AFilteredValue_IsUsedUp_SoTheSameValueDoesNotFireWhenTheConditionBecomesTrue()
    {
        await InitializeAsync();

        // Characterises the rule: a value the condition turned down is handled, and is not looked at again.
        var trigger = await SeedHttpTriggerAsync(HttpPolling("{{ input.response.body.version }}", "{{ input.response.body.ready == true }}"));

        Http.Answer("""{"version":"7","ready":false}""");
        await CheckAsync(trigger);

        Http.Answer("""{"version":"7","ready":true}""");
        await CheckAsync(trigger);

        (await RunsOfAsync(trigger.Id)).Should().BeEmpty();
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("")]
    [InlineData("<html>maintenance</html>")]
    public async Task AnswerThatIsNotJson_ShouldNotBreakTheCheck(string body)
    {
        await InitializeAsync();

        var trigger = await SeedHttpTriggerAsync(HttpPolling(_versionKey, "{{ input.response.body.version == \"1\" }}"));
        Http.Answer(body, mediaType: "application/json");

        var act = () => CheckAsync(trigger);

        await act.Should().NotThrowAsync();
        (await RunsOfAsync(trigger.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task AnswerWithNoBody_ShouldStillBeAnEventWithItsStatus()
    {
        await InitializeAsync();

        var trigger = await SeedHttpTriggerAsync(HttpPolling(null, "{{ input.response.status == 204 }}"));
        Http.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));

        await CheckAsync(trigger);

        (await RunsOfAsync(trigger.Id)).Should().HaveCount(1);
    }

    [Fact]
    public async Task ATimeout_ShouldBeTheLastError_NotFire_AndBeCheckedAgainAfterTheInterval()
    {
        await InitializeAsync();

        var trigger = await SeedHttpTriggerAsync(HttpPolling(_versionKey, timeoutSeconds: 1));
        Http.Respond = async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return null;
        };

        var due = await CheckAsync(trigger);

        due.Should().Be(Start.UtcDateTime.AddSeconds(30));
        (await RunsOfAsync(trigger.Id)).Should().BeEmpty();
        (await ReloadAsync(trigger.Id)).LastError.Should().Contain("not answered within 1 seconds");
    }

    [Fact]
    public async Task AConnectionThatFails_ShouldBeTheLastError_AndTheNextCheckStillHappens()
    {
        await InitializeAsync();

        var trigger = await SeedHttpTriggerAsync();
        var checker = NewChecker();

        Http.Respond = (_, _) => throw new HttpRequestException("name resolution failed");
        await CheckAsync(trigger, checker);

        (await ReloadAsync(trigger.Id)).LastError.Should().Contain("name resolution failed");

        Http.Answer("""{"version":"1"}""");
        await CheckAsync(trigger, checker);

        (await RunsOfAsync(trigger.Id)).Should().HaveCount(1);
        (await ReloadAsync(trigger.Id)).LastError.Should().BeNull();
    }

    [Fact]
    public async Task ACheckThatIsCancelled_ShouldBeCancelled_NotRecordedAsAnError()
    {
        await InitializeAsync();

        var trigger = await SeedHttpTriggerAsync();
        Http.Respond = async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return null;
        };

        using var cts = new CancellationTokenSource();
        var task = NewChecker().CheckAsync(await ReloadAsync(trigger.Id), Instance, cts.Token);

        await cts.CancelAsync();

        await task.Invoking(t => t).Should().ThrowAsync<OperationCanceledException>();
        (await ReloadAsync(trigger.Id)).LastError.Should().BeNull();
    }

    [Fact]
    public async Task ASecretThatIsMissing_ShouldNotSendTheRequest_AndShouldNotLeakAnythingBeyondItsName()
    {
        await InitializeAsync();

        var config = HttpPolling(_versionKey);
        config.Http.SecretHeaders["Authorization"] = "no-such-secret";
        var trigger = await SeedHttpTriggerAsync(config);
        Http.Answer("""{"version":"1"}""");

        await CheckAsync(trigger);

        Http.Calls.Should().Be(0);
        (await RunsOfAsync(trigger.Id)).Should().BeEmpty();
        (await ReloadAsync(trigger.Id)).LastError.Should().Be("The secret 'no-such-secret' cannot be read.");
    }

    [Fact]
    public async Task StoredSettingsThatCannotBeRead_ShouldBeTheLastError_AndTheMinimumIntervalApplies()
    {
        await InitializeAsync();

        var trigger = await SeedHttpTriggerAsync(change: t => t.Config = """{"intervalSeconds":"soon","source":"http"}""");

        var due = await CheckAsync(trigger);

        due.Should().Be(Start.UtcDateTime.AddSeconds(EventTriggerConfig.MinIntervalSeconds));
        (await ReloadAsync(trigger.Id)).LastError.Should().NotBeNullOrEmpty();
        Http.Calls.Should().Be(0);
    }

    [Fact]
    public async Task ATriggerOfAKindThatIsNotChecked_ShouldBeLookedAtAgainInAnHour()
    {
        await InitializeAsync();

        var trigger = await SeedTriggerAsync(await SeedWorkflowAsync(), WorkflowTriggerKind.Webhook, HttpPolling());

        (await CheckAsync(trigger)).Should().Be(Start.UtcDateTime.AddHours(1));
    }

    [Fact]
    public async Task AnInstanceThatLostTheLease_ShouldWriteNoState()
    {
        await InitializeAsync();

        var trigger = await SeedHttpTriggerAsync(change: t => t.LeasedBy = "someone-else");
        Http.Answer("""{"version":"1"}""");

        await CheckAsync(trigger, instance: "stale-instance");

        var stored = await ReloadAsync(trigger.Id);
        stored.Watermark.Should().BeNull();
        stored.LastCheckedAt.Should().BeNull();
        stored.LeasedBy.Should().Be("someone-else");
    }

    [Fact]
    public async Task TheRunOfAPollingTrigger_ShouldBeInTheProjectOfTheTrigger()
    {
        await InitializeAsync();

        var project = await SeedProjectAsync();
        var workflow = await SeedWorkflowAsync(project.Id);
        var trigger = await SeedTriggerAsync(workflow, WorkflowTriggerKind.Polling, HttpPolling(_versionKey));
        Http.Answer("""{"version":"1"}""");

        await CheckAsync(trigger);

        (await RunsOfAsync(trigger.Id)).Single().ProjectId.Should().Be(project.Id);
    }

    #endregion

    #region Job polling

    private async Task<(ScheduledJob Job, WorkflowTrigger Trigger)> SeedJobPollingAsync(Action<ScheduledJob> changeJob = null, int? projectId = null, string dedupeKey = "{{ input.result.count }}")
    {
        var job = await SeedJobAsync(projectId);

        if (changeJob != null)
        {
            changeJob(job);
            await GetDbContext().ScheduledJobs.Where(j => j.Id == job.Id).ExecuteUpdateAsync(s => s.SetProperty(j => j.IsActive, job.IsActive).SetProperty(j => j.IsExternal, job.IsExternal));
        }

        var config = new PollingTriggerConfig { Source = "job", JobId = job.Id, IntervalSeconds = 60, DedupeKey = dedupeKey };

        return (job, await SeedTriggerAsync(await SeedWorkflowAsync(projectId), WorkflowTriggerKind.Polling, config));
    }

    private async Task EndOccurrenceAsync(string runtimeState, JobOccurrenceStatus status, string result = null, string exception = null)
    {
        var id = JobPollingSource.ReadState(runtimeState)!.OccurrenceId;

        await GetDbContext().JobOccurrences.Where(o => o.Id == id)
                            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, status).SetProperty(o => o.Result, result).SetProperty(o => o.Exception, exception));
    }

    [Fact]
    public async Task JobPolling_ShouldStartTheJob_WaitForIt_AndFireWithItsResult()
    {
        await InitializeAsync();

        var (job, trigger) = await SeedJobPollingAsync();
        var checker = NewChecker();

        // First check: the job is started, and its result is looked at soon.
        var due = await CheckAsync(trigger, checker);

        due.Should().Be(Start.UtcDateTime.AddSeconds(EventTriggerConfig.MinIntervalSeconds));

        var waiting = await ReloadAsync(trigger.Id);
        var pending = JobPollingSource.ReadState(waiting.RuntimeState);
        pending.Should().NotBeNull();
        (await GetDbContext().JobOccurrences.SingleAsync(o => o.Id == pending!.OccurrenceId)).JobId.Should().Be(job.Id);
        (await RunsOfAsync(trigger.Id)).Should().BeEmpty();
        waiting.LastCheckedAt.Should().BeNull("it has not looked at a result yet");

        // Second check: the job still runs.
        Clock.Advance(TimeSpan.FromSeconds(10));
        (await CheckAsync(trigger, checker)).Should().Be(Clock.GetUtcNow().UtcDateTime.AddSeconds(EventTriggerConfig.MinIntervalSeconds));
        (await RunsOfAsync(trigger.Id)).Should().BeEmpty();
        JobPollingSource.ReadState((await ReloadAsync(trigger.Id)).RuntimeState).Should().Be(pending);

        // Third check: it ended.
        await EndOccurrenceAsync(waiting.RuntimeState, JobOccurrenceStatus.Completed, result: """{"count":5}""");
        Clock.Advance(TimeSpan.FromSeconds(10));
        (await CheckAsync(trigger, checker)).Should().Be(Clock.GetUtcNow().UtcDateTime.AddSeconds(60), "its own interval now");

        var run = (await RunsOfAsync(trigger.Id)).Should().ContainSingle().Subject;
        var input = JsonNode.Parse(run.Input)!;
        ((int)input["result"]!["count"]!).Should().Be(5);
        ((string)input["status"]).Should().Be("Completed");

        var done = await ReloadAsync(trigger.Id);
        done.RuntimeState.Should().BeNull("nothing is pending any more");
        done.Watermark.Should().Be("5");
    }

    [Fact]
    public async Task JobPolling_SameResultTwice_ShouldFireOnce()
    {
        await InitializeAsync();

        var (job, trigger) = await SeedJobPollingAsync();
        var checker = NewChecker();

        for (var round = 0; round < 2; round++)
        {
            await CheckAsync(trigger, checker);
            await EndOccurrenceAsync((await ReloadAsync(trigger.Id)).RuntimeState, JobOccurrenceStatus.Completed, result: """{"count":5}""");
            await CheckAsync(trigger, checker);
        }

        (await RunsOfAsync(trigger.Id)).Should().HaveCount(1);
        (await GetDbContext().JobOccurrences.CountAsync(o => o.JobId == job.Id && o.Status == JobOccurrenceStatus.Completed)).Should().Be(2, "the job ran on each round");
    }

    [Fact]
    public async Task JobPolling_ThatFails_ShouldFireWithTheErrorForAConditionToRead()
    {
        await InitializeAsync();

        var (_, trigger) = await SeedJobPollingAsync(dedupeKey: null);
        var checker = NewChecker();

        await CheckAsync(trigger, checker);
        await EndOccurrenceAsync((await ReloadAsync(trigger.Id)).RuntimeState, JobOccurrenceStatus.Failed, exception: "database is down");
        await CheckAsync(trigger, checker);

        var run = (await RunsOfAsync(trigger.Id)).Should().ContainSingle().Subject;
        ((string)JsonNode.Parse(run.Input)!["error"]).Should().Be("database is down");
    }

    [Fact]
    public async Task JobPolling_WhoseOccurrenceWasDeleted_ShouldBeAnErrorAndStartOverNextTime()
    {
        await InitializeAsync();

        var (_, trigger) = await SeedJobPollingAsync();
        var checker = NewChecker();

        await CheckAsync(trigger, checker);

        var pending = JobPollingSource.ReadState((await ReloadAsync(trigger.Id)).RuntimeState)!;
        await GetDbContext().JobOccurrences.Where(o => o.Id == pending.OccurrenceId).ExecuteDeleteAsync();

        var due = await CheckAsync(trigger, checker);

        due.Should().Be(Start.UtcDateTime.AddSeconds(60), "an error waits for the interval");

        var stored = await ReloadAsync(trigger.Id);
        stored.LastError.Should().Contain("deleted before it ended");
        stored.RuntimeState.Should().BeNull();
    }

    [Fact]
    public async Task JobPolling_ThatNeverEnds_ShouldBeGivenUpOnAfterTheMaximumWait()
    {
        await InitializeAsync();

        var (_, trigger) = await SeedJobPollingAsync();
        var checker = NewChecker();

        await CheckAsync(trigger, checker);

        Clock.Advance(EventTriggerChecker.MaxJobWait - TimeSpan.FromSeconds(1));
        await CheckAsync(trigger, checker);
        (await ReloadAsync(trigger.Id)).RuntimeState.Should().NotBeNull("it is still waited for");
        (await ReloadAsync(trigger.Id)).LastError.Should().BeNull();

        Clock.Advance(TimeSpan.FromSeconds(2));
        await CheckAsync(trigger, checker);

        var stored = await ReloadAsync(trigger.Id);
        stored.LastError.Should().Contain("did not end within 60 minutes");
        stored.RuntimeState.Should().BeNull("the next check starts the job again");
        (await RunsOfAsync(trigger.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task JobPolling_OfAJobThatIsNotActive_ShouldBeAnError_AndStartNoOccurrence()
    {
        await InitializeAsync();

        var (job, trigger) = await SeedJobPollingAsync(j => j.IsActive = false);

        await CheckAsync(trigger);

        (await ReloadAsync(trigger.Id)).LastError.Should().Contain("is not active");
        (await GetDbContext().JobOccurrences.CountAsync(o => o.JobId == job.Id)).Should().Be(0);
    }

    [Fact]
    public async Task JobPolling_OfAnExternalJob_ShouldBeRefused()
    {
        await InitializeAsync();

        var (_, trigger) = await SeedJobPollingAsync(j => j.IsExternal = true);

        await CheckAsync(trigger);

        (await ReloadAsync(trigger.Id)).LastError.Should().Contain("external job cannot be run");
    }

    [Fact]
    public async Task JobPolling_OfAJobInAnotherProject_ShouldNotRunIt()
    {
        await InitializeAsync();

        var other = await SeedProjectAsync();
        var foreignJob = await SeedJobAsync(other.Id);
        var config = new PollingTriggerConfig { Source = "job", JobId = foreignJob.Id, IntervalSeconds = 60 };
        var trigger = await SeedTriggerAsync(await SeedWorkflowAsync(), WorkflowTriggerKind.Polling, config);

        await CheckAsync(trigger);

        (await ReloadAsync(trigger.Id)).LastError.Should().Contain("does not exist in this project");
        (await GetDbContext().JobOccurrences.CountAsync(o => o.JobId == foreignJob.Id)).Should().Be(0);
    }

    #endregion
}
