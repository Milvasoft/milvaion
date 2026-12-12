using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Dtos.WorkflowDtos;
using Milvaion.Application.Features.Workflows.WorkflowTriggers;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Types.Structs;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.Triggers;

/// <summary>
/// The commands that create, change, try and delete triggers: their validation, the rules that need the database, what
/// a change resets, and what the list gives back.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class WorkflowTriggerCommandTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : EventTriggerTestBase(factory, output)
{
    private IMediator Mediator => _serviceProvider.GetRequiredService<IMediator>();

    private static JsonObject Json(string json) => JsonNode.Parse(json)!.AsObject();

    private static string MessageOf<T>(Milvasoft.Components.Rest.MilvaResponse.Response<T> response) => string.Join(" | ", response.Messages?.Select(m => m.Message) ?? []);

    private Task<Milvasoft.Components.Rest.MilvaResponse.Response<WorkflowTriggerTokenDto>> CreateAsync(Guid workflowId, WorkflowTriggerKind kind, string config, string name = "trigger", int rate = 60)
        => Mediator.Send(new CreateWorkflowTriggerCommand { WorkflowId = workflowId, Name = name, Kind = kind, Config = config == null ? null : Json(config), RateLimitPerMinute = rate });

    private string PollingConfig(string extra = "") => $$"""{"source":"http","intervalSeconds":60,"http":{"url":"https://status.example.com/api"}{{extra}}}""";

    #region Create

    [Fact]
    public async Task Create_ShouldStoreAWebhookWithAHashOfItsToken_NotTheToken()
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();

        var response = await CreateAsync(workflow.Id, WorkflowTriggerKind.Webhook, null);

        response.IsSuccess.Should().BeTrue(MessageOf(response));
        response.Data.Token.Should().NotBeNullOrEmpty();

        var stored = await ReloadAsync(response.Data.Id);
        stored.TokenHash.Should().NotBeNullOrEmpty().And.NotBe(response.Data.Token);
        stored.Config.Should().BeNull();
    }

    [Fact]
    public async Task Create_OfAnEventTriggerWithoutSettings_ShouldBeRefused()
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();

        var response = await CreateAsync(workflow.Id, WorkflowTriggerKind.Polling, null);

        response.IsSuccess.Should().BeFalse();
        MessageOf(response).Should().Contain("needs its settings");
        (await GetDbContext().WorkflowTriggers.CountAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Create_WithoutAName_ShouldBeRefused(string name)
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();

        (await CreateAsync(workflow.Id, WorkflowTriggerKind.Webhook, null, name)).IsSuccess.Should().BeFalse();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10_001)]
    public async Task Create_WithARateLimitOutOfRange_ShouldBeRefused(int rate)
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();

        (await CreateAsync(workflow.Id, WorkflowTriggerKind.Webhook, null, rate: rate)).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task Create_OnAWorkflowThatDoesNotExist_ShouldBeRefused()
    {
        await InitializeAsync();

        var response = await CreateAsync(Guid.NewGuid(), WorkflowTriggerKind.Webhook, null);

        response.IsSuccess.Should().BeFalse();
        MessageOf(response).Should().Contain("Workflow not found");
    }

    [Theory]
    [InlineData("""{"source":"http","intervalSeconds":1,"http":{"url":"https://example.com"}}""", "intervalSeconds")]
    [InlineData("""{"source":"http","http":{"url":"file:///etc/passwd"}}""", "http.url")]
    [InlineData("""{"source":"http","http":{"url":"https://u:p@example.com"}}""", "credentials")]
    [InlineData("""{"source":"http","http":{"url":"https://example.com"},"condition":"{{ steps.a.result }}"}""", "no steps")]
    [InlineData("""{"source":"http","http":{"url":"https://example.com"},"unknownSetting":1}""", "cannot be read")]
    public async Task Create_WithSettingsThatAreWrong_ShouldSayWhatIsWrong_AndStoreNothing(string config, string expected)
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();

        var response = await CreateAsync(workflow.Id, WorkflowTriggerKind.Polling, config);

        response.IsSuccess.Should().BeFalse();
        MessageOf(response).Should().Contain(expected);
        (await GetDbContext().WorkflowTriggers.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Create_OfAPollingTrigger_ShouldStoreTheNormalisedSettings_AndLookRightAway()
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();

        var response = await CreateAsync(workflow.Id, WorkflowTriggerKind.Polling, PollingConfig(""","condition":"  {{ input.response.status == 200 }}  " """));

        response.IsSuccess.Should().BeTrue(MessageOf(response));

        var stored = await ReloadAsync(response.Data.Id);
        stored.ProjectId.Should().Be(workflow.ProjectId);
        stored.NextCheckAt.Should().BeNull();
        stored.TokenHash.Should().BeNull();
        JsonNode.Parse(stored.Config)!["condition"]!.GetValue<string>().Should().Be("{{ input.response.status == 200 }}", "texts are trimmed");
    }

    [Fact]
    public async Task Create_WithASecretHeader_ShouldNeedThePermissionToChooseWhereASecretGoes_WhetherOrNotTheSecretExists()
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();
        var config = PollingConfig(""","http2":null""").Replace(""","http2":null""", "").Replace("\"url\":\"https://status.example.com/api\"", "\"url\":\"https://status.example.com/api\",\"secretHeaders\":{\"Authorization\":\"some-secret\"}");

        var response = await CreateAsync(workflow.Id, WorkflowTriggerKind.Polling, config);

        response.IsSuccess.Should().BeFalse();
        MessageOf(response).Should().Contain("permission is required");
        MessageOf(response).Should().NotContain("some-secret", "the answer does not tell which secrets exist");
        (await GetDbContext().WorkflowTriggers.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Create_OfAFlowTriggerOnAJobThatDoesNotExist_ShouldBeRefused()
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();

        var response = await CreateAsync(workflow.Id, WorkflowTriggerKind.Flow, $$"""{"sourceType":"job","sourceId":"{{Guid.NewGuid()}}"}""");

        response.IsSuccess.Should().BeFalse();
        MessageOf(response).Should().Contain("job to watch does not exist");
    }

    [Fact]
    public async Task Create_OfAFlowTriggerOnItsOwnWorkflow_ShouldBeRefused()
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();

        var response = await CreateAsync(workflow.Id, WorkflowTriggerKind.Flow, $$"""{"sourceType":"workflow","sourceId":"{{workflow.Id}}"}""");

        response.IsSuccess.Should().BeFalse();
        MessageOf(response).Should().Contain("own end");
    }

    [Fact]
    public async Task Create_OfAFlowTriggerOnAnotherWorkflow_ShouldRememberWhatItWatches()
    {
        await InitializeAsync();

        var watched = await SeedWorkflowAsync();
        var workflow = await SeedWorkflowAsync();

        var response = await CreateAsync(workflow.Id, WorkflowTriggerKind.Flow, $$"""{"sourceType":"workflow","sourceId":"{{watched.Id}}","states":["Failure","failure"]}""");

        response.IsSuccess.Should().BeTrue(MessageOf(response));
        (await ReloadAsync(response.Data.Id)).SourceId.Should().Be(watched.Id);
        JsonNode.Parse((await ReloadAsync(response.Data.Id)).Config)!["states"]!.AsArray().Count.Should().Be(1, "states that repeat are kept once");
    }

    [Fact]
    public async Task Create_OfAPollingTriggerThatRunsAnExternalJob_OrOneThatIsMissing_ShouldBeRefused()
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();
        var external = await SeedJobAsync(isExternal: true);

        var onExternal = await CreateAsync(workflow.Id, WorkflowTriggerKind.Polling, $$"""{"source":"job","jobId":"{{external.Id}}"}""");
        var missing = await CreateAsync(workflow.Id, WorkflowTriggerKind.Polling, $$"""{"source":"job","jobId":"{{Guid.NewGuid()}}"}""");

        MessageOf(onExternal).Should().Contain("external job cannot be run");
        MessageOf(missing).Should().Contain("job to run does not exist");
    }

    #endregion

    #region Update

    private async Task<WorkflowTrigger> SeedStoredPollingAsync(Action<WorkflowTrigger> change = null)
    {
        var workflow = await SeedWorkflowAsync();
        var config = EventTriggerConfig.Parse(WorkflowTriggerKind.Polling, Json(PollingConfig()), out _);

        return await SeedTriggerAsync(workflow, WorkflowTriggerKind.Polling, config, t =>
        {
            t.LeasedBy = null;
            t.LeaseExpiresAt = null;
            t.NextCheckAt = DateTime.UtcNow.AddDays(1);
            change?.Invoke(t);
        });
    }

    [Fact]
    public async Task Update_WithNewSettings_ShouldLookRightAway_AndForgetWhatTheOldOnesWaitedFor()
    {
        await InitializeAsync();

        var trigger = await SeedStoredPollingAsync(t => t.RuntimeState = """{"occurrenceId":"x"}""");

        var response = await Mediator.Send(new UpdateWorkflowTriggerCommand { TriggerId = trigger.Id, Config = new UpdateProperty<JsonObject>(Json(PollingConfig(""","dedupeKey":"{{ input.response.body.v }}" """))) });

        response.IsSuccess.Should().BeTrue(MessageOf(response));

        var stored = await ReloadAsync(trigger.Id);
        stored.NextCheckAt.Should().BeNull();
        stored.RuntimeState.Should().BeNull();
        stored.Config.Should().Contain("dedupeKey");
    }

    [Fact]
    public async Task Update_WithTheSameSettings_ShouldNotDisturbTheTrigger()
    {
        await InitializeAsync();

        var trigger = await SeedStoredPollingAsync(t => t.RuntimeState = """{"occurrenceId":"x"}""");
        var storedNext = (await ReloadAsync(trigger.Id)).NextCheckAt;

        var response = await Mediator.Send(new UpdateWorkflowTriggerCommand { TriggerId = trigger.Id, Config = new UpdateProperty<JsonObject>(Json(trigger.Config)) });

        response.IsSuccess.Should().BeTrue(MessageOf(response));

        var stored = await ReloadAsync(trigger.Id);
        stored.NextCheckAt.Should().Be(storedNext);
        stored.RuntimeState.Should().NotBeNull();
    }

    [Fact]
    public async Task Update_WithWrongSettings_ShouldChangeNothing()
    {
        await InitializeAsync();

        var trigger = await SeedStoredPollingAsync();

        var response = await Mediator.Send(new UpdateWorkflowTriggerCommand
        {
            TriggerId = trigger.Id,
            Name = new UpdateProperty<string>("renamed"),
            Config = new UpdateProperty<JsonObject>(Json("""{"source":"http","http":{"url":"ftp://x"}}""")),
        });

        response.IsSuccess.Should().BeFalse();

        var stored = await ReloadAsync(trigger.Id);
        stored.Name.Should().NotBe("renamed");
        JsonNode.DeepEquals(JsonNode.Parse(stored.Config), JsonNode.Parse(trigger.Config)).Should().BeTrue();
    }

    [Fact]
    public async Task Update_TurningATriggerBackOn_ShouldMakeItLookRightAway()
    {
        await InitializeAsync();

        var trigger = await SeedStoredPollingAsync(t => t.IsEnabled = false);

        (await Mediator.Send(new UpdateWorkflowTriggerCommand { TriggerId = trigger.Id, IsEnabled = new UpdateProperty<bool>(true) })).IsSuccess.Should().BeTrue();

        var stored = await ReloadAsync(trigger.Id);
        stored.IsEnabled.Should().BeTrue();
        stored.NextCheckAt.Should().BeNull();
    }

    [Fact]
    public async Task Update_WithResetState_ShouldForgetTheWatermark_TheErrorAndTheEventsItHandled()
    {
        await InitializeAsync();

        var trigger = await SeedStoredPollingAsync(t => { t.Watermark = "\"1\""; t.LastError = "old"; t.LastErrorAt = DateTime.UtcNow; t.RuntimeState = "{}"; });
        var store = NewStore();
        await store.TryAddEventAsync(trigger.Id, "e1", CancellationToken.None);

        (await Mediator.Send(new UpdateWorkflowTriggerCommand { TriggerId = trigger.Id, ResetState = true })).IsSuccess.Should().BeTrue();

        var stored = await ReloadAsync(trigger.Id);
        stored.Watermark.Should().BeNull();
        stored.LastError.Should().BeNull();
        stored.LastErrorAt.Should().BeNull();
        stored.RuntimeState.Should().BeNull();
        stored.NextCheckAt.Should().BeNull();
        (await FiringCountAsync(trigger.Id)).Should().Be(0);
    }

    [Fact]
    public async Task Update_OfAnEventTrigger_WithAWebhooksFields_ShouldBeRefused_AndTheOtherWayAround()
    {
        await InitializeAsync();

        var polling = await SeedStoredPollingAsync();
        var webhook = (await CreateAsync((await SeedWorkflowAsync()).Id, WorkflowTriggerKind.Webhook, null)).Data;

        var onEvent = await Mediator.Send(new UpdateWorkflowTriggerCommand { TriggerId = polling.Id, ResponseTimeoutSeconds = new UpdateProperty<int?>(5) });
        var onWebhook = await Mediator.Send(new UpdateWorkflowTriggerCommand { TriggerId = webhook.Id, ResetState = true });

        MessageOf(onEvent).Should().Contain("Only a webhook");
        MessageOf(onWebhook).Should().Contain("no state");
    }

    [Fact]
    public async Task Create_OfAWebhookForAService_ShouldNeedItsSigningSecret()
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();

        MessageOf(await CreateAsync(workflow.Id, WorkflowTriggerKind.Webhook, """{"preset":"stripe"}""")).Should().Contain("signing secret");
        MessageOf(await CreateAsync(workflow.Id, WorkflowTriggerKind.Webhook, """{"preset":"slack"}""")).Should().Contain("preset");

        var plain = await CreateAsync(workflow.Id, WorkflowTriggerKind.Webhook, null, name: "plain");
        plain.IsSuccess.Should().BeTrue();
        (await ReloadAsync(plain.Data.Id)).Config.Should().BeNullOrEmpty();
    }

    [Fact]
    public async Task Update_OfATriggerThatDoesNotExist_ShouldBeNotFound()
    {
        await InitializeAsync();

        var response = await Mediator.Send(new UpdateWorkflowTriggerCommand { TriggerId = Guid.NewGuid(), IsEnabled = new UpdateProperty<bool>(false) });

        MessageOf(response).Should().Contain("Trigger not found");
    }

    [Fact]
    public async Task Update_WithARateLimitOutOfRange_ShouldBeRefused()
    {
        await InitializeAsync();

        var trigger = await SeedStoredPollingAsync();

        (await Mediator.Send(new UpdateWorkflowTriggerCommand { TriggerId = trigger.Id, RateLimitPerMinute = new UpdateProperty<int>(0) })).IsSuccess.Should().BeFalse();
        (await ReloadAsync(trigger.Id)).RateLimitPerMinute.Should().Be(60);
    }

    #endregion

    #region Rotate, delete, list

    [Fact]
    public async Task Rotate_OfAnEventTrigger_ShouldBeRefused_AndOfAWebhookGiveANewTokenThatReplacesTheOld()
    {
        await InitializeAsync();

        var polling = await SeedStoredPollingAsync();
        var webhook = (await CreateAsync((await SeedWorkflowAsync()).Id, WorkflowTriggerKind.Webhook, null)).Data;
        var before = (await ReloadAsync(webhook.Id)).TokenHash;

        (await Mediator.Send(new RotateWorkflowTriggerTokenCommand { TriggerId = polling.Id })).IsSuccess.Should().BeFalse();

        var rotated = await Mediator.Send(new RotateWorkflowTriggerTokenCommand { TriggerId = webhook.Id });

        rotated.Data.Token.Should().NotBe(webhook.Token);
        (await ReloadAsync(webhook.Id)).TokenHash.Should().NotBe(before);
    }

    [Fact]
    public async Task Delete_ShouldRemoveTheTrigger_AndAnUnknownOneIsNotFound()
    {
        await InitializeAsync();

        var trigger = await SeedStoredPollingAsync();

        (await Mediator.Send(new DeleteWorkflowTriggerCommand { TriggerId = trigger.Id })).IsSuccess.Should().BeTrue();
        (await GetDbContext().WorkflowTriggers.AnyAsync(t => t.Id == trigger.Id)).Should().BeFalse();

        MessageOf(await Mediator.Send(new DeleteWorkflowTriggerCommand { TriggerId = Guid.NewGuid() })).Should().Contain("Trigger not found");
    }

    [Fact]
    public async Task List_ShouldNotGiveBackTokensOrHashesOrLeases_OnlyTheNamesOfSecrets()
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();
        var webhook = (await CreateAsync(workflow.Id, WorkflowTriggerKind.Webhook, null)).Data;
        var polling = await SeedTriggerAsync(workflow, WorkflowTriggerKind.Polling, EventTriggerConfig.Parse(WorkflowTriggerKind.Polling, Json(PollingConfig().Replace("\"url\":\"https://status.example.com/api\"", "\"url\":\"https://status.example.com/api\",\"secretHeaders\":{\"Authorization\":\"vault-key\"}")), out _), t => t.LeasedBy = "instance-9");
        var hash = (await ReloadAsync(webhook.Id)).TokenHash;

        var response = await Mediator.Send(new GetWorkflowTriggersQuery { WorkflowId = workflow.Id });
        var json = JsonSerializer.Serialize(response.Data);

        response.Data.Should().HaveCount(2);
        json.Should().NotContain(webhook.Token).And.NotContain(hash).And.NotContain("instance-9");
        json.Should().Contain("vault-key", "the name of a secret is part of the settings, its value is never stored here");
        response.Data.Single(t => t.Id == polling.Id).IsActive.Should().BeTrue("it is held by an instance");
    }

    [Fact]
    public async Task List_ShouldGiveOnlyTheTriggersOfThatWorkflow()
    {
        await InitializeAsync();

        var first = await SeedWorkflowAsync();
        var second = await SeedWorkflowAsync();
        var config = EventTriggerConfig.Parse(WorkflowTriggerKind.Polling, Json(PollingConfig()), out _);

        await SeedTriggerAsync(first, WorkflowTriggerKind.Polling, config);
        await SeedTriggerAsync(second, WorkflowTriggerKind.Polling, config);

        (await Mediator.Send(new GetWorkflowTriggersQuery { WorkflowId = first.Id })).Data.Should().HaveCount(1);
    }

    #endregion

    #region Test

    [Fact]
    public async Task Test_OfAWebhook_ShouldBeRefused()
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();

        var response = await Mediator.Send(new TestWorkflowTriggerCommand { WorkflowId = workflow.Id, Kind = WorkflowTriggerKind.Webhook, Config = Json("{}") });

        response.IsSuccess.Should().BeFalse();
        MessageOf(response).Should().Contain("tried by calling them");
    }

    [Fact]
    public async Task Test_WithNeitherSettingsNorATrigger_ShouldBeRefused()
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();

        MessageOf(await Mediator.Send(new TestWorkflowTriggerCommand { WorkflowId = workflow.Id, Kind = WorkflowTriggerKind.Polling })).Should().Contain("Send the settings");
    }

    [Fact]
    public async Task Test_OfASavedTriggerOfAnotherWorkflowOrKind_ShouldBeRefused()
    {
        await InitializeAsync();

        var trigger = await SeedStoredPollingAsync();
        var other = await SeedWorkflowAsync();

        MessageOf(await Mediator.Send(new TestWorkflowTriggerCommand { WorkflowId = other.Id, TriggerId = trigger.Id, Kind = WorkflowTriggerKind.Polling })).Should().Contain("Trigger not found");
        MessageOf(await Mediator.Send(new TestWorkflowTriggerCommand { WorkflowId = trigger.WorkflowId, TriggerId = trigger.Id, Kind = WorkflowTriggerKind.File })).Should().Contain("kind of a trigger cannot change");
    }

    [Fact]
    public async Task Test_OfAFlowTriggerWhoseJobNeverRan_ShouldSayThereIsNothingToTry()
    {
        await InitializeAsync();

        var job = await SeedJobAsync();
        var workflow = await SeedWorkflowAsync();

        var response = await Mediator.Send(new TestWorkflowTriggerCommand { WorkflowId = workflow.Id, Kind = WorkflowTriggerKind.Flow, Config = Json($$"""{"sourceType":"job","sourceId":"{{job.Id}}"}""") });

        response.IsSuccess.Should().BeTrue(MessageOf(response));
        response.Data.Success.Should().BeTrue();
        response.Data.Message.Should().Contain("has not ended yet");
        response.Data.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task Test_OfAFlowTrigger_ShouldTryTheConditionOnTheLastEnd_AndStartNothing()
    {
        await InitializeAsync();

        var job = await SeedJobAsync();
        var workflow = await SeedWorkflowAsync();
        await SeedEndedOccurrenceAsync(job, JobOccurrenceStatus.Failed, exception: "old failure");
        await SeedEndedOccurrenceAsync(job, JobOccurrenceStatus.Completed, result: """{"rows":9}""");

        var response = await Mediator.Send(new TestWorkflowTriggerCommand
        {
            WorkflowId = workflow.Id,
            Kind = WorkflowTriggerKind.Flow,
            Config = Json($$$"""{"sourceType":"job","sourceId":"{{{job.Id}}}","states":["success"],"condition":"{{ input.result.rows > 5 }}"}"""),
        });

        response.IsSuccess.Should().BeTrue(MessageOf(response));

        var seen = response.Data.Events.Should().ContainSingle().Subject;
        seen.ConditionMet.Should().BeTrue();
        seen.Error.Should().BeNull();
        response.Data.Message.Should().Contain("would start a run");

        (await GetDbContext().WorkflowRuns.CountAsync()).Should().Be(0, "a test starts no run");
        (await GetDbContext().WorkflowTriggerFirings.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Test_OfAFlowTrigger_WhoseLastEndIsNotOneOfTheStates_ShouldSaySo()
    {
        await InitializeAsync();

        var job = await SeedJobAsync();
        var workflow = await SeedWorkflowAsync();
        await SeedEndedOccurrenceAsync(job, JobOccurrenceStatus.Completed);

        var response = await Mediator.Send(new TestWorkflowTriggerCommand { WorkflowId = workflow.Id, Kind = WorkflowTriggerKind.Flow, Config = Json($$"""{"sourceType":"job","sourceId":"{{job.Id}}","states":["failure"]}""") });

        response.Data.Message.Should().Contain("would not start a run");
    }

    [Fact]
    public async Task Test_OfAPollingTriggerThatRunsAJob_ShouldNotRunTheJob()
    {
        await InitializeAsync();

        var job = await SeedJobAsync();
        var workflow = await SeedWorkflowAsync();
        await SeedEndedOccurrenceAsync(job, JobOccurrenceStatus.Completed, result: """{"count":2}""");
        var before = await GetDbContext().JobOccurrences.CountAsync();

        var response = await Mediator.Send(new TestWorkflowTriggerCommand { WorkflowId = workflow.Id, Kind = WorkflowTriggerKind.Polling, Config = Json($$"""{"source":"job","jobId":"{{job.Id}}"}""") });

        response.IsSuccess.Should().BeTrue(MessageOf(response));
        response.Data.Message.Should().Contain("was not run for the test");
        response.Data.Events.Should().ContainSingle();
        (await GetDbContext().JobOccurrences.CountAsync()).Should().Be(before);
    }

    [Fact]
    public async Task Test_WithWrongSettings_ShouldSayWhatIsWrong_AndReachNothing()
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();

        var response = await Mediator.Send(new TestWorkflowTriggerCommand { WorkflowId = workflow.Id, Kind = WorkflowTriggerKind.Polling, Config = Json("""{"source":"http","http":{"url":"nope"}}""") });

        response.IsSuccess.Should().BeFalse();
        MessageOf(response).Should().Contain("http.url");
    }

    #endregion
}
