using FluentAssertions;
using Milvaion.Application.Dtos.ProjectDtos;
using Milvaion.Application.Features.Projects.Moving;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.InfrastructureTests.Projects;

/// <summary>
/// What moving jobs and workflows takes along, and what stops it.
/// </summary>
[Trait("Category", "Unit")]
public class ProjectMovePlannerTests
{
    private const int _source = 1;
    private const int _target = 2;

    private static readonly Guid _jobA = Guid.NewGuid();
    private static readonly Guid _jobB = Guid.NewGuid();
    private static readonly Guid _jobC = Guid.NewGuid();
    private static readonly Guid _flow = Guid.NewGuid();
    private static readonly Guid _child = Guid.NewGuid();
    private static readonly Guid _other = Guid.NewGuid();
    private static readonly Guid _calendar = Guid.NewGuid();

    private static HashSet<string> Names(params string[] names) => new(names, StringComparer.OrdinalIgnoreCase);

    private static WorkflowDefinition Definition(params WorkflowStepDefinition[] steps) => new() { Steps = [.. steps] };

    private static WorkflowStepDefinition Task(Guid jobId) => new() { Id = Guid.NewGuid(), Key = "t" + jobId.ToString("N")[..6], NodeType = WorkflowNodeType.Task, JobId = jobId };

    private static WorkflowStepDefinition Sub(Guid workflowId) => new() { Id = Guid.NewGuid(), Key = "s", NodeType = WorkflowNodeType.SubWorkflow, Config = new JsonObject { ["workflowId"] = workflowId.ToString() } };

    private static ProjectMoveSnapshot Snapshot(IReadOnlyList<ProjectMoveJob> jobs = null,
                                                IReadOnlyList<ProjectMoveWorkflow> workflows = null,
                                                HashSet<string> targetSecrets = null,
                                                bool targetArchived = false) => new()
    {
        SourceName = "Default",
        TargetName = "Retail",
        TargetArchived = targetArchived,
        SourceJobs = jobs ??
        [
            new(_jobA, "A", """{"token":"{{secret:api-token}}"}""", "HttpRequestSenderJob", "http-worker", [_calendar], 0, 10),
            new(_jobB, "B", "{}", "Job", "w", [], 0, 5),
            new(_jobC, "C", "{}", "Job", "w", [], 0, 1),
        ],
        SourceWorkflows = workflows ??
        [
            new(_flow, "Flow", Definition(Task(_jobA), Sub(_child)), null, 0, 3),
            new(_child, "Child", Definition(Task(_jobB)), null, 0, 2),
        ],
        SourceSecrets = Names("api-token"),
        TargetSecrets = targetSecrets ?? Names(),
        SourceCalendars = new Dictionary<Guid, string> { [_calendar] = "holidays" },
        TargetCalendars = Names("holidays"),
    };

    private static ProjectMoveRequest Request(Guid[] jobs = null, Guid[] workflows = null, bool copy = false)
        => new() { SourceProjectId = _source, TargetProjectId = _target, JobIds = [.. jobs ?? []], WorkflowIds = [.. workflows ?? []], CopyMissingDependencies = copy };

    [Fact]
    public void Workflow_TakesItsJobsAndSubWorkflowsAlong()
    {
        var plan = ProjectMovePlanner.Plan(Request(workflows: [_flow], copy: true), Snapshot());

        plan.Workflows.Select(w => w.Id).Should().BeEquivalentTo([_flow, _child]);
        plan.Jobs.Select(j => j.Id).Should().BeEquivalentTo([_jobA, _jobB]);
        plan.Jobs.Single(j => j.Id == _jobB).Reason.Should().Contain("Child");
        plan.Occurrences.Should().Be(15);
        plan.WorkflowRuns.Should().Be(5);
        plan.CanMove.Should().BeTrue();
    }

    [Fact]
    public void JobUsedByAWorkflowThatStays_IsRefused()
    {
        var plan = ProjectMovePlanner.Plan(Request(jobs: [_jobB]), Snapshot());

        plan.CanMove.Should().BeFalse();
        plan.Blockers.Should().Contain(b => b.Name == "B" && b.Message.Contains("Child"));
    }

    [Fact]
    public void SubWorkflowThatAnotherStayingWorkflowRuns_IsRefused()
    {
        var workflows = new List<ProjectMoveWorkflow>
        {
            new(_flow, "Flow", Definition(Sub(_child)), null, 0, 0),
            new(_child, "Child", Definition(Task(_jobB)), null, 0, 0),
            new(_other, "Other", Definition(Sub(_child)), null, 0, 0),
        };

        var plan = ProjectMovePlanner.Plan(Request(workflows: [_flow]), Snapshot(workflows: workflows));

        plan.Blockers.Should().Contain(b => b.Kind == ProjectMoveResourceKind.Workflow && b.Name == "Child" && b.Message.Contains("Other"));
    }

    [Fact]
    public void DraftReferences_CountToo()
    {
        var workflows = new List<ProjectMoveWorkflow>
        {
            new(_flow, "Flow", Definition(), Definition(Task(_jobC)), 0, 0),
        };

        var plan = ProjectMovePlanner.Plan(Request(jobs: [_jobC]), Snapshot(workflows: workflows));

        plan.Blockers.Should().Contain(b => b.Name == "C");
    }

    [Fact]
    public void MissingSecret_IsRefused_UnlessCopied()
    {
        var refused = ProjectMovePlanner.Plan(Request(jobs: [_jobA]), Snapshot(workflows: []));

        refused.CanMove.Should().BeFalse();
        refused.Blockers.Should().ContainSingle(b => b.Kind == ProjectMoveResourceKind.Secret && b.Name == "api-token");

        var copied = ProjectMovePlanner.Plan(Request(jobs: [_jobA], copy: true), Snapshot(workflows: []));

        copied.CanMove.Should().BeTrue();
        copied.Dependencies.Should().Contain(d => d.Kind == ProjectMoveResourceKind.Secret && d.Status == ProjectMoveDependencyStatus.Copy);
        copied.Dependencies.Should().Contain(d => d.Kind == ProjectMoveResourceKind.Calendar && d.Status == ProjectMoveDependencyStatus.InTarget);
    }

    [Fact]
    public void SecretOfTheSameNameInTheTarget_IsUsed_WithAWarning()
    {
        var plan = ProjectMovePlanner.Plan(Request(jobs: [_jobA]), Snapshot(workflows: [], targetSecrets: Names("API-TOKEN")));

        plan.CanMove.Should().BeTrue();
        plan.Dependencies.Single(d => d.Kind == ProjectMoveResourceKind.Secret).Status.Should().Be(ProjectMoveDependencyStatus.InTarget);
        plan.Warnings.Should().Contain(w => w.Contains("api-token"));
    }

    [Fact]
    public void ReferenceToAnInstanceSecret_IsNotADependency()
    {
        var jobs = new List<ProjectMoveJob> { new(_jobA, "A", """{"p":"{{secret:env:SMTP_PASSWORD}}"}""", "Job", "w", [], 0, 0) };

        var plan = ProjectMovePlanner.Plan(Request(jobs: [_jobA]), Snapshot(jobs: jobs, workflows: []));

        plan.Dependencies.Should().BeEmpty();
        plan.CanMove.Should().BeTrue();
    }

    [Fact]
    public void RunningWork_IsRefused()
    {
        var jobs = new List<ProjectMoveJob> { new(_jobA, "A", "{}", "Job", "w", [], 2, 0) };

        var plan = ProjectMovePlanner.Plan(Request(jobs: [_jobA]), Snapshot(jobs: jobs, workflows: []));

        plan.Blockers.Should().ContainSingle(b => b.Message.Contains("queued or running"));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ArchivedTarget_OrTheSameProject_IsRefused(bool archived, bool sameProject)
    {
        var request = Request(jobs: [_jobC]);

        if (sameProject)
            request.TargetProjectId = _source;

        var plan = ProjectMovePlanner.Plan(request, Snapshot(targetArchived: archived));

        plan.CanMove.Should().BeFalse();
        plan.Jobs.Should().BeEmpty();
    }

    [Fact]
    public void JobOfAnotherProject_IsRefused()
    {
        var plan = ProjectMovePlanner.Plan(Request(jobs: [Guid.NewGuid()]), Snapshot());

        plan.Blockers.Should().ContainSingle(b => b.Message.Contains("not in the source project"));
    }

    [Fact]
    public void ApprovalChannelMissingInTheTarget_IsRefused_AndNeverCopied()
    {
        var approval = new WorkflowStepDefinition { Id = Guid.NewGuid(), Key = "a", NodeType = WorkflowNodeType.Approval, Config = new JsonObject { ["title"] = "ok", ["channels"] = new JsonArray("ops-slack") } };
        var workflows = new List<ProjectMoveWorkflow> { new(_flow, "Flow", Definition(approval), null, 0, 0) };

        var plan = ProjectMovePlanner.Plan(Request(workflows: [_flow], copy: true), Snapshot(workflows: workflows));

        plan.Blockers.Should().ContainSingle(b => b.Kind == ProjectMoveResourceKind.NotificationChannel && b.Name == "ops-slack");
    }

    [Fact]
    public void GatewayWorkerOfAnotherProject_IsWarnedAbout_BrokerWorkerIsNot()
    {
        var jobs = new List<ProjectMoveJob>
        {
            new(_jobA, "A", "{}", "Job", "http-worker-01", [], 0, 0),
            new(_jobB, "B", "{}", "Job", "rabbit-worker", [], 0, 0),
            new(_jobC, "C", "{}", "Job", "gone-worker", [], 0, 0),
        };

        var snapshot = Snapshot(jobs: jobs, workflows: []);
        snapshot = new ProjectMoveSnapshot
        {
            SourceName = snapshot.SourceName,
            TargetName = snapshot.TargetName,
            SourceJobs = snapshot.SourceJobs,
            GatewayProjects = new Dictionary<string, int> { ["http-worker-01"] = _source },
            RegisteredWorkers = new HashSet<string> { "http-worker-01", "rabbit-worker" },
        };

        var plan = ProjectMovePlanner.Plan(Request(jobs: [_jobA, _jobB, _jobC]), snapshot);

        plan.CanMove.Should().BeTrue("a missing worker does not stop a move, it is only warned about");
        plan.Warnings.Should().ContainSingle(w => w.Contains("No worker in 'Retail' serves http-worker-01") && w.Contains("WorkerGateway.Connect") && w.Contains("'A'"));
        plan.Warnings.Should().ContainSingle(w => w.Contains("rabbit-worker") && w.Contains("keep receiving"));
        plan.Warnings.Should().ContainSingle(w => w.Contains("No worker is registered as gone-worker"));
        plan.Warnings.Should().NotContain(w => w.Contains("serves rabbit-worker"));
    }

    [Fact]
    public void GatewayWorkerOfTheTarget_IsNotWarnedAbout()
    {
        var jobs = new List<ProjectMoveJob> { new(_jobA, "A", "{}", "Job", "Retail-Worker", [], 0, 0) };

        var plan = ProjectMovePlanner.Plan(Request(jobs: [_jobA]), new ProjectMoveSnapshot
        {
            SourceName = "Default",
            TargetName = "Retail",
            SourceJobs = jobs,
            GatewayProjects = new Dictionary<string, int> { ["retail-worker"] = _target },
            RegisteredWorkers = new HashSet<string> { "retail-worker" },
        });

        plan.Warnings.Should().BeEmpty();
    }
}
