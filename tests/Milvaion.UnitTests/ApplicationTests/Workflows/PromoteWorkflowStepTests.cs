using FluentAssertions;
using Milvaion.Application.Features.Workflows.InlineTasks;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Workflows;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Milvasoft.Milvaion.Sdk.Models;
using Moq;
using System.Linq.Expressions;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

/// <summary>
/// Repositories over plain lists, with the behaviour of the database for the calls the inline task code makes.
/// </summary>
internal static class InlineTaskFakes
{
    public static JsonObject Json(string json) => JsonNode.Parse(json).AsObject();

    public static IWorkerStore Workers(params CachedWorker[] workers)
    {
        var store = new Mock<IWorkerStore>();

        store.Setup(s => s.GetWorkerAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((string id, CancellationToken _) => workers.FirstOrDefault(w => w.WorkerId == id));

        return store.Object;
    }

    public static CachedWorker Worker(string id, Dictionary<string, string> routing) => new() { WorkerId = id, JobNames = [.. routing.Keys], RoutingPatterns = routing };

    public static Mock<IMilvaionRepositoryBase<ScheduledJob>> Jobs(List<ScheduledJob> rows)
    {
        var mock = new Mock<IMilvaionRepositoryBase<ScheduledJob>>();

        mock.Setup(r => r.GetByIdAsync(It.IsAny<object>(), It.IsAny<Expression<Func<ScheduledJob, bool>>>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((object id, Expression<Func<ScheduledJob, bool>> _, bool _, bool _, CancellationToken _) => rows.Find(j => j.Id == (Guid)id));

        mock.Setup(r => r.GetAllAsync(It.IsAny<Expression<Func<ScheduledJob, bool>>>(), It.IsAny<Expression<Func<ScheduledJob, ScheduledJob>>>(), It.IsAny<Expression<Func<ScheduledJob, bool>>>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Expression<Func<ScheduledJob, bool>> condition, Expression<Func<ScheduledJob, ScheduledJob>> projection, Expression<Func<ScheduledJob, bool>> _, bool _, bool _, CancellationToken _) =>
                rows.Where(condition?.Compile() ?? (_ => true)).Select(projection?.Compile() ?? (e => e)).ToList());

        mock.Setup(r => r.AddAsync(It.IsAny<ScheduledJob>(), It.IsAny<CancellationToken>())).Callback<ScheduledJob, CancellationToken>((e, _) => rows.Add(e)).ReturnsAsync(1);
        mock.Setup(r => r.UpdateAsync(It.IsAny<ScheduledJob>(), It.IsAny<CancellationToken>())).ReturnsAsync(1);

        return mock;
    }

    public static Mock<IMilvaionRepositoryBase<Workflow>> Workflows(params Workflow[] rows)
    {
        var mock = new Mock<IMilvaionRepositoryBase<Workflow>>();

        mock.Setup(r => r.GetByIdAsync(It.IsAny<object>(), It.IsAny<Expression<Func<Workflow, bool>>>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((object id, Expression<Func<Workflow, bool>> _, bool _, bool _, CancellationToken _) => rows.FirstOrDefault(w => w.Id == (Guid)id));

        mock.Setup(r => r.UpdateAsync(It.IsAny<Workflow>(), It.IsAny<CancellationToken>())).ReturnsAsync(1);

        return mock;
    }
}

public class PromoteWorkflowStepTests
{
    private static JsonObject Json(string json) => InlineTaskFakes.Json(json);

    private static readonly Guid _workflowId = Guid.Parse("0193b6a1-7c2e-7d4f-9a1b-000000000001");
    private static readonly Guid _stepId = Guid.Parse("0193b6a1-7c2e-7d4f-9a1b-000000000002");

    private static WorkflowStepDefinition InlineStep(Guid? id = null, string name = "Send mail", string worker = "mail", string jobType = "Send", string routing = null) => new()
    {
        Id = id ?? _stepId,
        Key = "send",
        NodeType = WorkflowNodeType.Task,
        StepName = name,
        Config = Json($$"""{ "inline": { "workerId": "{{worker}}", "jobType": "{{jobType}}"{{(routing == null ? "" : $", \"routingPattern\": \"{routing}\"")}} } }"""),
        Input = JsonNode.Parse("""{ "subject": "Hi", "to": "{{ input.mail }}", "options": { "html": true, "cc": "{{ input.cc }}" } }"""),
    };

    private static Workflow NewWorkflow(WorkflowDefinition published = null, WorkflowDefinition draft = null) => new()
    {
        Id = _workflowId,
        Name = "Nightly",
        ProjectId = 3,
        Version = 4,
        Definition = published ?? new WorkflowDefinition { Steps = [InlineStep()] },
        DraftDefinition = draft,
        Versions = [],
    };

    private static ScheduledJob OwnedJob(Guid? stepId = null, string worker = "mail", string jobType = "Send") => new()
    {
        Id = Guid.CreateVersion7(),
        DisplayName = "Nightly / Send mail",
        Description = "Inline step",
        Tags = WorkflowInlineJobs.Tag,
        WorkerId = worker,
        JobNameInWorker = jobType,
        RoutingPattern = "mail.send",
        JobData = """{"subject":"Hi","options":{"html":true}}""",
        IsActive = false,
        Version = 2,
        OwnerWorkflowId = _workflowId,
        OwnerStepId = stepId ?? _stepId,
    };

    private static CachedWorker MailWorker(params string[] jobTypes) => InlineTaskFakes.Worker("mail", jobTypes.ToDictionary(j => j, j => $"mail.{j.ToLowerInvariant()}"));

    private sealed record Run(Milvasoft.Components.Rest.MilvaResponse.Response<Guid> Response, Mock<IMilvaionRepositoryBase<ScheduledJob>> Jobs, Mock<IMilvaionRepositoryBase<Workflow>> Workflows);

    private static async Task<Run> PromoteAsync(Workflow workflow, List<ScheduledJob> jobs, Guid stepId, string jobName = null, IWorkerStore workers = null)
    {
        var jobRepository = InlineTaskFakes.Jobs(jobs);
        var workflowRepository = InlineTaskFakes.Workflows(workflow);

        var response = await new PromoteWorkflowStepCommandHandler(workflowRepository.Object, jobRepository.Object, workers ?? InlineTaskFakes.Workers(MailWorker("Send", "Other")))
            .Handle(new PromoteWorkflowStepCommand { WorkflowId = workflow.Id, StepId = stepId, JobName = jobName }, CancellationToken.None);

        return new Run(response, jobRepository, workflowRepository);
    }

    #region Refusals

    [Fact]
    public async Task Promote_OfAnUnknownWorkflow_ShouldFail_WithoutTouchingJobs()
    {
        var jobs = new List<ScheduledJob>();
        var jobRepository = InlineTaskFakes.Jobs(jobs);
        var workflows = InlineTaskFakes.Workflows();

        var response = await new PromoteWorkflowStepCommandHandler(workflows.Object, jobRepository.Object, InlineTaskFakes.Workers()).Handle(new PromoteWorkflowStepCommand { WorkflowId = Guid.NewGuid(), StepId = _stepId }, default);

        response.IsSuccess.Should().BeFalse();
        response.Messages.Single().Message.Should().Be("Workflow not found.");
        jobRepository.Verify(r => r.AddAsync(It.IsAny<ScheduledJob>(), It.IsAny<CancellationToken>()), Times.Never);
        jobRepository.Verify(r => r.UpdateAsync(It.IsAny<ScheduledJob>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Promote_OfAnUnknownStep_ShouldFail_AndChangeNothing()
    {
        var workflow = NewWorkflow();
        var jobs = new List<ScheduledJob>();

        var run = await PromoteAsync(workflow, jobs, Guid.NewGuid());

        run.Response.IsSuccess.Should().BeFalse();
        run.Response.Messages.Single().Message.Should().Be("The workflow has no inline step with this id.");
        jobs.Should().BeEmpty();
        run.Workflows.Verify(r => r.UpdateAsync(It.IsAny<Workflow>(), It.IsAny<CancellationToken>()), Times.Never);
        workflow.Versions.Should().BeEmpty();
        workflow.Version.Should().Be(4);
    }

    [Fact]
    public async Task Promote_OfAStepThatIsAnExistingJobStep_ShouldFail()
    {
        var step = new WorkflowStepDefinition { Id = _stepId, Key = "a", NodeType = WorkflowNodeType.Task, StepName = "A", JobId = Guid.NewGuid() };
        var jobs = new List<ScheduledJob>();

        var run = await PromoteAsync(NewWorkflow(new WorkflowDefinition { Steps = [step] }), jobs, _stepId);

        run.Response.IsSuccess.Should().BeFalse();
        run.Response.Messages.Single().Message.Should().Contain("no inline step");
        jobs.Should().BeEmpty();
    }

    [Fact]
    public async Task Promote_OfANodeThatIsNotATask_ShouldFail_EvenWithInlineConfig()
    {
        var step = InlineStep();

        step.NodeType = WorkflowNodeType.Condition;

        var run = await PromoteAsync(NewWorkflow(new WorkflowDefinition { Steps = [step] }), [], _stepId);

        run.Response.IsSuccess.Should().BeFalse();
        run.Response.Messages.Single().Message.Should().Contain("no inline step");
    }

    [Fact]
    public async Task Promote_TwiceInARow_ShouldFailTheSecondTime_BecauseTheStepIsNoLongerInline()
    {
        var workflow = NewWorkflow();
        var jobs = new List<ScheduledJob>();

        var first = await PromoteAsync(workflow, jobs, _stepId);
        var second = await PromoteAsync(workflow, jobs, _stepId);

        first.Response.IsSuccess.Should().BeTrue();
        second.Response.IsSuccess.Should().BeFalse();
        second.Response.Messages.Single().Message.Should().Contain("no inline step");
        jobs.Should().ContainSingle();
        workflow.Versions.Should().ContainSingle("the failed second promote adds no version");
    }

    [Fact]
    public async Task Promote_WhenTheWorkerIsUnknown_ShouldRefuseAndCreateNoJob()
    {
        var workflow = NewWorkflow();
        var jobs = new List<ScheduledJob>();

        var run = await PromoteAsync(workflow, jobs, _stepId, workers: InlineTaskFakes.Workers());

        run.Response.IsSuccess.Should().BeFalse();
        run.Response.Messages.Single().Message.Should().Contain("Worker 'mail' is not known");
        jobs.Should().BeEmpty();
        workflow.Definition.Steps.Single().JobId.Should().BeNull();
        WorkflowInlineTasks.IsInline(workflow.Definition.Steps.Single()).Should().BeTrue("a refused promote leaves the step inline");
    }

    [Fact]
    public async Task Promote_WhenTheWorkerHasNoSuchJobType_ShouldRefuse()
    {
        var run = await PromoteAsync(NewWorkflow(), [], _stepId, workers: InlineTaskFakes.Workers(MailWorker("Other")));

        run.Response.IsSuccess.Should().BeFalse();
        run.Response.Messages.Single().Message.Should().Contain("has no job type 'Send'");
    }

    [Fact]
    public async Task Promote_WhenTheJobBehindTheStepCannotBeFound_ShouldFail()
    {
        var workflow = NewWorkflow();
        var jobRepository = InlineTaskFakes.Jobs([]);

        jobRepository.Setup(r => r.GetByIdAsync(It.IsAny<object>(), It.IsAny<Expression<Func<ScheduledJob, bool>>>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>())).ReturnsAsync((ScheduledJob)null);

        var response = await new PromoteWorkflowStepCommandHandler(InlineTaskFakes.Workflows(workflow).Object, jobRepository.Object, InlineTaskFakes.Workers(MailWorker("Send")))
            .Handle(new PromoteWorkflowStepCommand { WorkflowId = _workflowId, StepId = _stepId }, default);

        response.IsSuccess.Should().BeFalse();
        response.Messages.Single().Message.Should().Be("The job of the step was not found.");
    }

    [Fact]
    public async Task Promote_WhenTheJobBelongsToAnotherWorkflow_ShouldFail_AndNotStealIt()
    {
        var workflow = NewWorkflow();
        var foreign = OwnedJob();
        var jobRepository = InlineTaskFakes.Jobs([foreign]);

        jobRepository.Setup(r => r.GetByIdAsync(It.IsAny<object>(), It.IsAny<Expression<Func<ScheduledJob, bool>>>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                     .ReturnsAsync(new ScheduledJob { Id = foreign.Id, OwnerWorkflowId = Guid.NewGuid(), OwnerStepId = _stepId });

        var response = await new PromoteWorkflowStepCommandHandler(InlineTaskFakes.Workflows(workflow).Object, jobRepository.Object, InlineTaskFakes.Workers(MailWorker("Send")))
            .Handle(new PromoteWorkflowStepCommand { WorkflowId = _workflowId, StepId = _stepId }, default);

        response.IsSuccess.Should().BeFalse();
        jobRepository.Verify(r => r.UpdateAsync(It.IsAny<ScheduledJob>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    #endregion

    #region Published definition

    [Fact]
    public async Task Promote_OfAPublishedStep_ShouldTurnTheOwnedJobIntoAJobOfItsOwn()
    {
        var workflow = NewWorkflow();
        var owned = OwnedJob();
        var jobs = new List<ScheduledJob> { owned };

        var run = await PromoteAsync(workflow, jobs, _stepId);

        run.Response.IsSuccess.Should().BeTrue();
        run.Response.Data.Should().Be(owned.Id);
        jobs.Should().ContainSingle("the existing job is reused, not duplicated");

        owned.OwnerWorkflowId.Should().BeNull();
        owned.OwnerStepId.Should().BeNull();
        owned.Tags.Should().BeNull();
        owned.DisplayName.Should().Be("Send mail");
        owned.Description.Should().Be("Promoted from step 'Send mail' of workflow 'Nightly'.");
        owned.WorkerId.Should().Be("mail");
        owned.JobNameInWorker.Should().Be("Send");
        owned.Version.Should().BeGreaterThan(2);
        JsonNode.DeepEquals(JsonNode.Parse(owned.JobData), JsonNode.Parse("""{"subject":"Hi","options":{"html":true}}""")).Should().BeTrue(owned.JobData);

        run.Jobs.Verify(r => r.UpdateAsync(owned, It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        run.Workflows.Verify(r => r.UpdateAsync(workflow, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Promote_OfAPublishedStep_ShouldPointTheStepAtTheJob_KeepOnlyExpressions_AndAddAVersion()
    {
        var workflow = NewWorkflow();
        var jobs = new List<ScheduledJob> { OwnedJob() };

        await PromoteAsync(workflow, jobs, _stepId);

        var step = workflow.Definition.Steps.Single();
        step.JobId.Should().Be(jobs.Single().Id);
        step.Config.Should().BeNull("the inline part was the only configuration");
        WorkflowInlineTasks.IsInline(step).Should().BeFalse();
        JsonNode.DeepEquals(step.Input, JsonNode.Parse("""{ "to": "{{ input.mail }}", "options": { "cc": "{{ input.cc }}" } }""")).Should().BeTrue(step.Input.ToJsonString());

        workflow.Version.Should().Be(5);
        workflow.Versions.Should().ContainSingle();
        workflow.Versions.Single().Version.Should().Be(4);
        workflow.Versions.Single().Steps.Single().JobId.Should().Be(jobs.Single().Id);
    }

    [Fact]
    public async Task Promote_ShouldKeepTheRestOfTheStepConfiguration()
    {
        var step = InlineStep();

        step.Config["timeout"] = 30;

        var workflow = NewWorkflow(new WorkflowDefinition { Steps = [step] });

        await PromoteAsync(workflow, [OwnedJob()], _stepId);

        workflow.Definition.Steps.Single().Config.ToJsonString().Should().Be("""{"timeout":30}""");
    }

    [Fact]
    public async Task Promote_OfAStepWithoutAJobYet_ShouldCreateIt_ForStepsSavedBeforeInlineJobsExisted()
    {
        var workflow = NewWorkflow();
        var jobs = new List<ScheduledJob>();

        var run = await PromoteAsync(workflow, jobs, _stepId);

        run.Response.IsSuccess.Should().BeTrue();
        jobs.Should().ContainSingle();
        jobs.Single().OwnerWorkflowId.Should().BeNull();
        jobs.Single().ProjectId.Should().Be(3);
        jobs.Single().IsActive.Should().BeFalse("it was never on the schedule; promoting does not start it");
        run.Response.Data.Should().Be(jobs.Single().Id);
    }

    [Theory]
    [InlineData("Weekly mail", "Weekly mail")]
    [InlineData("  Padded  ", "Padded")]
    [InlineData("", "Send mail")]
    [InlineData("   ", "Send mail")]
    [InlineData(null, "Send mail")]
    public async Task Promote_ShouldNameTheJobAfterTheRequestOrTheStep(string requested, string expected)
    {
        var jobs = new List<ScheduledJob> { OwnedJob() };

        await PromoteAsync(NewWorkflow(), jobs, _stepId, requested);

        jobs.Single().DisplayName.Should().Be(expected);
    }

    [Fact]
    public async Task Promote_WithABlankStepNameAndNoRequestedName_ShouldKeepTheJobsName()
    {
        var workflow = NewWorkflow(new WorkflowDefinition { Steps = [InlineStep(name: " ")] });
        var owned = OwnedJob();

        await PromoteAsync(workflow, [owned], _stepId);

        owned.DisplayName.Should().Be("Nightly / send", "the sync names it after the workflow and the step key");
    }

    [Fact]
    public async Task Promote_WithANameThatAnotherJobAlreadyHas_ShouldStillSucceed_BecauseJobNamesAreNotUnique()
    {
        var existing = new ScheduledJob { Id = Guid.CreateVersion7(), DisplayName = "Send mail", WorkerId = "mail", JobNameInWorker = "Send", JobData = "{}" };
        var jobs = new List<ScheduledJob> { existing, OwnedJob() };

        var run = await PromoteAsync(NewWorkflow(), jobs, _stepId, "Send mail");

        run.Response.IsSuccess.Should().BeTrue();
        jobs.Count(j => j.DisplayName == "Send mail").Should().Be(2);
        existing.Version.Should().Be(1, "the other job is not touched");
        existing.JobData.Should().Be("{}");
    }

    [Fact]
    public async Task Promote_ShouldLeaveJobsOfOtherStepsAndWorkflowsAlone()
    {
        var otherStepId = Guid.NewGuid();
        var workflow = NewWorkflow(new WorkflowDefinition { Steps = [InlineStep(), InlineStep(otherStepId, "Other step", "mail", "Other")] });
        var thisJob = OwnedJob();
        var otherStepJob = OwnedJob(otherStepId, jobType: "Other");
        var foreignJob = OwnedJob();

        foreignJob.OwnerWorkflowId = Guid.NewGuid();

        await PromoteAsync(workflow, [thisJob, otherStepJob, foreignJob], _stepId);

        thisJob.OwnerWorkflowId.Should().BeNull();
        otherStepJob.OwnerWorkflowId.Should().Be(_workflowId);
        otherStepJob.OwnerStepId.Should().Be(otherStepId);
        foreignJob.OwnerWorkflowId.Should().NotBeNull();
        WorkflowInlineTasks.IsInline(workflow.Definition.Steps[1]).Should().BeTrue();
    }

    #endregion

    #region Draft

    [Fact]
    public async Task Promote_WithADraft_ShouldChangeTheDraft_AndLeaveThePublishedStepInline()
    {
        var published = new WorkflowDefinition { Steps = [InlineStep(routing: "mail.old")] };
        var draft = new WorkflowDefinition { Steps = [InlineStep(jobType: "Other")] };
        var workflow = NewWorkflow(published, draft);
        var jobs = new List<ScheduledJob> { OwnedJob(jobType: "Other") };

        var run = await PromoteAsync(workflow, jobs, _stepId);

        run.Response.IsSuccess.Should().BeTrue();
        WorkflowInlineTasks.IsInline(workflow.Definition.Steps.Single()).Should().BeTrue("the published step keeps running what its version holds");
        workflow.DraftDefinition.Steps.Single().JobId.Should().Be(jobs.Single().Id);
        WorkflowInlineTasks.IsInline(workflow.DraftDefinition.Steps.Single()).Should().BeFalse();
        workflow.Versions.Should().BeEmpty("a draft change is not a new version until it is published");
        workflow.Version.Should().Be(4);
        jobs.Single().JobNameInWorker.Should().Be("Other", "the job takes the draft's job type");
    }

    [Fact]
    public async Task Promote_OfAStepThatExistsOnlyInTheDraft_ShouldWork()
    {
        var workflow = NewWorkflow(new WorkflowDefinition { Steps = [] }, new WorkflowDefinition { Steps = [InlineStep()] });

        var run = await PromoteAsync(workflow, [], _stepId);

        run.Response.IsSuccess.Should().BeTrue();
        workflow.Definition.Steps.Should().BeEmpty();
        workflow.DraftDefinition.Steps.Single().JobId.Should().Be(run.Response.Data);
    }

    #endregion

    [Fact]
    public void Validator_ShouldRequireIdsAndBoundTheName()
    {
        var validator = new PromoteWorkflowStepCommandValidator();

        validator.Validate(new PromoteWorkflowStepCommand { WorkflowId = _workflowId, StepId = _stepId, JobName = new string('a', 200) }).IsValid.Should().BeTrue();
        validator.Validate(new PromoteWorkflowStepCommand { WorkflowId = _workflowId, StepId = _stepId, JobName = new string('a', 201) }).IsValid.Should().BeFalse();
        validator.Validate(new PromoteWorkflowStepCommand { StepId = _stepId }).IsValid.Should().BeFalse();
        validator.Validate(new PromoteWorkflowStepCommand { WorkflowId = _workflowId }).IsValid.Should().BeFalse();
    }
}

public class WorkflowInlineJobsTests
{
    private static readonly Workflow _workflow = new() { Id = Guid.Parse("0193b6a1-7c2e-7d4f-9a1b-000000000001"), Name = "Nightly", ProjectId = 3 };

    private static WorkflowStepDefinition Step(string key = "send", string name = "Send mail", string config = """{ "inline": { "workerId": "mail", "jobType": "Send" } }""", string input = null) => new()
    {
        Id = Guid.CreateVersion7(),
        Key = key,
        NodeType = WorkflowNodeType.Task,
        StepName = name,
        Config = config == null ? null : InlineTaskFakes.Json(config),
        Input = input == null ? null : JsonNode.Parse(input),
    };

    private static CachedWorker MailWorker(Dictionary<string, string> routing) => InlineTaskFakes.Worker("mail", routing);

    private static Task<string> SyncAsync(WorkflowDefinition definition, bool published, List<ScheduledJob> rows, IWorkerStore workers, out Mock<IMilvaionRepositoryBase<ScheduledJob>> repository)
    {
        repository = InlineTaskFakes.Jobs(rows);

        return WorkflowInlineJobs.SyncAsync(_workflow, definition, published, repository.Object, workers, default);
    }

    [Fact]
    public async Task Sync_WithoutInlineSteps_ShouldDoNothing()
    {
        var rows = new List<ScheduledJob>();

        (await SyncAsync(new WorkflowDefinition { Steps = [Step(config: null)] }, true, rows, InlineTaskFakes.Workers(), out var repository)).Should().BeNull();
        (await WorkflowInlineJobs.SyncAsync(_workflow, null, true, repository.Object, InlineTaskFakes.Workers(), default)).Should().BeNull();

        rows.Should().BeEmpty();
        repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Sync_ShouldCreateAnInactiveTaggedJobPerInlineStep_AndFillTheRoutingFromTheWorker()
    {
        var first = Step("a", "First", input: """{ "subject": "Hi", "to": "{{ input.mail }}" }""");
        var second = Step("b", "Second");
        var rows = new List<ScheduledJob>();

        var error = await SyncAsync(new WorkflowDefinition { Steps = [first, second] }, true, rows, InlineTaskFakes.Workers(MailWorker(new() { ["Send"] = "mail.send" })), out _);

        error.Should().BeNull();
        rows.Should().HaveCount(2);

        var job = rows.Single(j => j.OwnerStepId == first.Id);
        job.OwnerWorkflowId.Should().Be(_workflow.Id);
        job.ProjectId.Should().Be(3);
        job.Tags.Should().Be(WorkflowInlineJobs.Tag);
        job.IsActive.Should().BeFalse();
        job.DisplayName.Should().Be("Nightly / First");
        job.RoutingPattern.Should().Be("mail.send");
        job.JobData.Should().Be("""{"subject":"Hi"}""");
        first.JobId.Should().Be(job.Id);
        WorkflowInlineTasks.Read(first.Config).RoutingPattern.Should().Be("mail.send");
    }

    [Fact]
    public async Task Sync_ShouldBeIdempotent_AndNotCreateASecondJobForTheSameStep()
    {
        var step = Step();
        var definition = new WorkflowDefinition { Steps = [step] };
        var rows = new List<ScheduledJob>();
        var workers = InlineTaskFakes.Workers(MailWorker(new() { ["Send"] = "mail.send" }));

        await SyncAsync(definition, true, rows, workers, out _);
        var id = step.JobId;
        await SyncAsync(definition, true, rows, workers, out var repository);

        rows.Should().ContainSingle();
        step.JobId.Should().Be(id);
        repository.Verify(r => r.UpdateAsync(It.IsAny<ScheduledJob>(), It.IsAny<CancellationToken>()), Times.Never, "nothing changed");
    }

    [Fact]
    public async Task Sync_OfAPublishedChange_ShouldUpdateTheJob_AndBumpItsVersionOnlyWhenTheDefinitionChanged()
    {
        var step = Step(input: """{ "subject": "Hi" }""");
        var definition = new WorkflowDefinition { Steps = [step] };
        var rows = new List<ScheduledJob>();
        var workers = InlineTaskFakes.Workers(MailWorker(new() { ["Send"] = "mail.send", ["Other"] = "mail.other" }));

        await SyncAsync(definition, true, rows, workers, out _);
        var job = rows.Single();

        step.StepName = "Renamed";
        await SyncAsync(definition, true, rows, workers, out _);
        job.DisplayName.Should().Be("Nightly / Renamed");
        job.Version.Should().Be(1, "a rename is not a change of what the job does");

        step.Config = InlineTaskFakes.Json("""{ "inline": { "workerId": "mail", "jobType": "Other" } }""");
        await SyncAsync(definition, true, rows, workers, out _);
        job.JobNameInWorker.Should().Be("Other");
        job.RoutingPattern.Should().Be("mail.other");
        job.Version.Should().Be(2);

        step.Input = JsonNode.Parse("""{ "subject": "Changed" }""");
        await SyncAsync(definition, true, rows, workers, out _);
        job.JobData.Should().Be("""{"subject":"Changed"}""");
        job.Version.Should().Be(3);
    }

    [Fact]
    public async Task Sync_OfADraft_ShouldCreateMissingJobs_ButNotChangeExistingOnes()
    {
        var step = Step(input: """{ "subject": "Draft" }""");
        var existing = new ScheduledJob { Id = Guid.CreateVersion7(), DisplayName = "Old", WorkerId = "mail", JobNameInWorker = "Send", RoutingPattern = "mail.send", JobData = """{"subject":"Live"}""", OwnerWorkflowId = _workflow.Id, OwnerStepId = step.Id, Version = 7 };
        var rows = new List<ScheduledJob> { existing };

        var error = await SyncAsync(new WorkflowDefinition { Steps = [step] }, false, rows, InlineTaskFakes.Workers(MailWorker(new() { ["Send"] = "mail.send" })), out var repository);

        error.Should().BeNull();
        existing.JobData.Should().Be("""{"subject":"Live"}""");
        existing.DisplayName.Should().Be("Old");
        existing.Version.Should().Be(7);
        step.JobId.Should().Be(existing.Id);
        repository.Verify(r => r.UpdateAsync(It.IsAny<ScheduledJob>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Sync_OfADraft_WithAnUnknownWorker_ShouldStillSave()
    {
        var rows = new List<ScheduledJob>();

        var error = await SyncAsync(new WorkflowDefinition { Steps = [Step()] }, false, rows, InlineTaskFakes.Workers(), out _);

        error.Should().BeNull("a draft may name a worker that is not up yet");
        rows.Should().ContainSingle();
    }

    [Fact]
    public async Task Sync_OfAPublishedStep_WithAnUnknownWorker_ShouldExplainHowToFixIt()
    {
        var rows = new List<ScheduledJob>();

        var error = await SyncAsync(new WorkflowDefinition { Steps = [Step()] }, true, rows, InlineTaskFakes.Workers(), out _);

        error.Should().Contain("Step 'Send mail'").And.Contain("Worker 'mail' is not known").And.Contain("Start it once");
        rows.Should().BeEmpty();
    }

    [Fact]
    public async Task Sync_OfAPublishedStep_WithAnUnknownWorker_ShouldPass_WhenTheStepGivesItsRouting()
    {
        var rows = new List<ScheduledJob>();
        var step = Step(config: """{ "inline": { "workerId": "ext", "jobType": "Run", "routingPattern": "ext.run" } }""");

        var error = await SyncAsync(new WorkflowDefinition { Steps = [step] }, true, rows, InlineTaskFakes.Workers(), out _);

        error.Should().BeNull();
        rows.Single().RoutingPattern.Should().Be("ext.run");
    }

    [Fact]
    public async Task Sync_OfAPublishedStep_WithAnUnknownWorker_ShouldPass_WhenItsJobAlreadyExistsForThatWorker()
    {
        var step = Step();
        var existing = new ScheduledJob { Id = Guid.CreateVersion7(), DisplayName = "Nightly / Send mail", WorkerId = "mail", JobNameInWorker = "Send", RoutingPattern = "mail.send", JobData = "{}", OwnerWorkflowId = _workflow.Id, OwnerStepId = step.Id };

        var error = await SyncAsync(new WorkflowDefinition { Steps = [step] }, true, [existing], InlineTaskFakes.Workers(), out _);

        error.Should().BeNull("the worker is offline now, but the job already knows it");
        WorkflowInlineTasks.Read(step.Config).RoutingPattern.Should().Be("mail.send");
    }

    [Fact]
    public async Task Sync_WithAJobTypeTheWorkerDoesNotHave_ShouldFail_EvenForADraft()
    {
        var rows = new List<ScheduledJob>();
        var workers = InlineTaskFakes.Workers(MailWorker(new() { ["Other"] = "mail.other" }));

        (await SyncAsync(new WorkflowDefinition { Steps = [Step()] }, false, rows, workers, out _)).Should().Contain("has no job type 'Send'");
        (await SyncAsync(new WorkflowDefinition { Steps = [Step()] }, true, rows, workers, out _)).Should().Contain("has no job type 'Send'");
        rows.Should().BeEmpty();
    }

    [Theory]
    [InlineData("""{ "inline": { "jobType": "Send" } }""", "workerId")]
    [InlineData("""{ "inline": { "workerId": "mail" } }""", "jobType")]
    [InlineData("""{ "inline": "text" }""", "inline")]
    public async Task Sync_WithAMalformedInlinePart_ShouldReturnTheErrorNamingTheStep(string config, string field)
    {
        var step = Step(config: config);

        // A string "inline" is not an object, so it is not an inline step at all and is skipped.
        var error = await SyncAsync(new WorkflowDefinition { Steps = [step] }, true, [], InlineTaskFakes.Workers(), out _);

        if (field == "inline")
            error.Should().BeNull();
        else
            error.Should().StartWith("Step 'Send mail', ").And.Contain(field);
    }

    [Fact]
    public async Task Sync_ShouldAskTheWorkerStoreOncePerWorker()
    {
        var store = new Mock<IWorkerStore>();

        store.Setup(s => s.GetWorkerAsync("mail", It.IsAny<CancellationToken>())).ReturnsAsync(MailWorker(new() { ["Send"] = "mail.send" }));

        await SyncAsync(new WorkflowDefinition { Steps = [Step("a"), Step("b"), Step("c")] }, true, [], store.Object, out _);

        store.Verify(s => s.GetWorkerAsync("mail", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Sync_WithoutAWorkerStore_ShouldTreatEveryWorkerAsUnknown()
    {
        var repository = InlineTaskFakes.Jobs([]);

        (await WorkflowInlineJobs.SyncAsync(_workflow, new WorkflowDefinition { Steps = [Step()] }, false, repository.Object, null, default)).Should().BeNull();
        (await WorkflowInlineJobs.SyncAsync(_workflow, new WorkflowDefinition { Steps = [Step()] }, true, repository.Object, null, default)).Should().Contain("is not known");
    }

    [Fact]
    public async Task Sync_ShouldIgnoreStepsThatAreNotInline()
    {
        var plain = Step(config: null);
        var other = Step(config: """{ "other": 1 }""");
        var rows = new List<ScheduledJob>();

        await SyncAsync(new WorkflowDefinition { Steps = [plain, other, Step()] }, true, rows, InlineTaskFakes.Workers(MailWorker(new() { ["Send"] = "m" })), out _);

        rows.Should().ContainSingle();
        plain.JobId.Should().BeNull();
        other.JobId.Should().BeNull();
    }

    [Fact]
    public void DisplayName_ShouldUseTheStepNameOrKey_AndCapAt200()
    {
        WorkflowInlineJobs.DisplayName(_workflow, Step(name: "Send")).Should().Be("Nightly / Send");
        WorkflowInlineJobs.DisplayName(_workflow, Step(key: "send-key", name: " ")).Should().Be("Nightly / send-key");
        WorkflowInlineJobs.DisplayName(_workflow, Step(name: new string('x', 500))).Should().HaveLength(200);
    }

    [Fact]
    public void UsedJobIds_ShouldCollectPublishedDraftAndVersionSteps()
    {
        var published = Guid.NewGuid();
        var draft = Guid.NewGuid();
        var old = Guid.NewGuid();

        var workflow = new Workflow
        {
            Definition = new WorkflowDefinition { Steps = [new WorkflowStepDefinition { JobId = published }, new WorkflowStepDefinition()] },
            DraftDefinition = new WorkflowDefinition { Steps = [new WorkflowStepDefinition { JobId = draft }, new WorkflowStepDefinition { JobId = published }] },
            Versions = [new WorkflowSnapshot { Steps = [new WorkflowStepSnapshot { JobId = old }] }, new WorkflowSnapshot()],
        };

        WorkflowInlineJobs.UsedJobIds(workflow).Should().BeEquivalentTo([published, draft, old]);
        WorkflowInlineJobs.UsedJobIds(new Workflow { Definition = null, Versions = null }).Should().BeEmpty();
    }

    [Fact]
    public async Task DeleteUnused_ShouldDeleteOnlyOwnedJobsNoStepOrVersionRefersTo()
    {
        var kept = Guid.NewGuid();
        var keptInVersion = Guid.NewGuid();
        var unused = Guid.NewGuid();

        var workflow = new Workflow
        {
            Id = _workflow.Id,
            Definition = new WorkflowDefinition { Steps = [new WorkflowStepDefinition { JobId = kept }] },
            Versions = [new WorkflowSnapshot { Steps = [new WorkflowStepSnapshot { JobId = keptInVersion }] }],
        };

        var rows = new List<ScheduledJob>
        {
            new() { Id = kept, OwnerWorkflowId = _workflow.Id },
            new() { Id = keptInVersion, OwnerWorkflowId = _workflow.Id },
            new() { Id = unused, OwnerWorkflowId = _workflow.Id },
            new() { Id = Guid.NewGuid(), OwnerWorkflowId = Guid.NewGuid() },
            new() { Id = Guid.NewGuid() },
        };

        var repository = InlineTaskFakes.Jobs(rows);
        Expression<Func<ScheduledJob, bool>> deleted = null;

        repository.Setup(r => r.ExecuteDeleteAsync(It.IsAny<Expression<Func<ScheduledJob, bool>>>(), It.IsAny<Milvasoft.DataAccess.EfCore.Utils.SetPropertyBuilder<ScheduledJob>>(), It.IsAny<CancellationToken>()))
                  .Callback<Expression<Func<ScheduledJob, bool>>, Milvasoft.DataAccess.EfCore.Utils.SetPropertyBuilder<ScheduledJob>, CancellationToken>((c, _, _) => deleted = c)
                  .ReturnsAsync(1);

        await WorkflowInlineJobs.DeleteUnusedAsync(workflow, repository.Object, default);

        deleted.Should().NotBeNull();
        rows.Where(deleted.Compile()).Select(j => j.Id).Should().Equal(unused);
    }

    [Fact]
    public async Task DeleteUnused_WhenEveryJobIsStillUsed_ShouldNotDelete()
    {
        var id = Guid.NewGuid();
        var workflow = new Workflow { Id = _workflow.Id, Definition = new WorkflowDefinition { Steps = [new WorkflowStepDefinition { JobId = id }] } };
        var repository = InlineTaskFakes.Jobs([new ScheduledJob { Id = id, OwnerWorkflowId = _workflow.Id }]);

        await WorkflowInlineJobs.DeleteUnusedAsync(workflow, repository.Object, default);

        repository.Verify(r => r.ExecuteDeleteAsync(It.IsAny<Expression<Func<ScheduledJob, bool>>>(), It.IsAny<Milvasoft.DataAccess.EfCore.Utils.SetPropertyBuilder<ScheduledJob>>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
