using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Infrastructure.BackgroundServices;
using Milvaion.Infrastructure.Persistence.Context;
using Milvaion.Infrastructure.Services.Triggers;
using Milvaion.Infrastructure.Services.Triggers.Sources;
using Milvaion.IntegrationTests.BackgroundServices;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.Net;
using System.Text;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.Triggers;

/// <summary>
/// A clock the test moves.
/// </summary>
public sealed class TestClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    /// <inheritdoc/>
    public override DateTimeOffset GetUtcNow() => _now;

    /// <summary>Moves the clock forward.</summary>
    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>
/// An HTTP client factory whose answers the test decides: nothing leaves the process.
/// </summary>
public sealed class StubHttpFactory : IHttpClientFactory
{
    private sealed class Handler(StubHttpFactory owner) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            owner.Calls++;

            return await owner.Respond(request, cancellationToken);
        }
    }

    /// <summary>What the next requests are answered with.</summary>
    public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Respond { get; set; } = (_, _) => Task.FromResult(Json("{}"));

    /// <summary>How many requests were sent.</summary>
    public int Calls { get; private set; }

    /// <summary>Answers every request with the body.</summary>
    public void Answer(string body, HttpStatusCode status = HttpStatusCode.OK, string mediaType = "application/json")
        => Respond = (_, _) => Task.FromResult(Json(body, status, mediaType));

    /// <summary>A response.</summary>
    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK, string mediaType = "application/json")
        => new(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) };

    /// <inheritdoc/>
    public HttpClient CreateClient(string name) => new(new Handler(this), disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
}

/// <summary>
/// Base of the event trigger tests: seeds workflows, jobs and triggers, and builds the services of the triggers over a
/// clock and an HTTP client the test controls.
/// </summary>
/// <remarks>
/// The host runs the real event trigger service too. It claims only triggers that are due, so triggers of the polling,
/// mail, file and queue kinds are seeded as held by a test instance whose lease does not end, with the next check far away.
/// </remarks>
public abstract class EventTriggerTestBase(ServicesWebApplicationFactory factory, ITestOutputHelper output) : BackgroundServiceTestBase(factory, output)
{
    /// <summary>The instance that holds the leases of the triggers the tests check.</summary>
    protected const string Instance = "test-instance";

    protected static readonly DateTimeOffset Start = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);

    protected TestClock Clock { get; } = new(Start);

    protected StubHttpFactory Http { get; } = new();

    protected IServiceScopeFactory ScopeFactory => _serviceProvider.GetRequiredService<IServiceScopeFactory>();

    protected EventTriggerStore NewStore() => new(ScopeFactory, Clock);

    protected EventTriggerFirer NewFirer(EventTriggerStore store) => new(ScopeFactory, store, _serviceProvider.GetRequiredService<IProjectContext>(), Clock, NullLogger<EventTriggerFirer>.Instance);

    protected EventTriggerChecker NewChecker(EventTriggerStore store = null)
    {
        store ??= NewStore();

        var options = Options.Create(new EventTriggerOptions());
        var secrets = _serviceProvider.GetRequiredService<EventTriggerSecrets>();

        return new EventTriggerChecker(NewFirer(store),
                                       store,
                                       new HttpPollingSource(Http, secrets, options),
                                       new JobPollingSource(ScopeFactory, Clock),
                                       _serviceProvider.GetRequiredService<ImapMailSource>(),
                                       _serviceProvider.GetRequiredService<FileSourceFactory>(),
                                       Clock,
                                       NullLogger<EventTriggerChecker>.Instance);
    }

    protected FlowTriggerDispatcher NewDispatcher(Action<EventTriggerOptions> configure = null)
    {
        var options = new EventTriggerOptions { Enabled = true };
        configure?.Invoke(options);

        var store = new EventTriggerStore(ScopeFactory, TimeProvider.System);
        var firer = new EventTriggerFirer(ScopeFactory, store, _serviceProvider.GetRequiredService<IProjectContext>(), TimeProvider.System, NullLogger<EventTriggerFirer>.Instance);

        return new FlowTriggerDispatcher(ScopeFactory, firer, store, Options.Create(options), NullLogger<FlowTriggerDispatcher>.Instance);
    }

    protected async Task<Project> SeedProjectAsync(bool archived = false)
    {
        var project = new Project { Slug = $"t{Guid.NewGuid():N}"[..20], Name = "Triggers", CreationDate = DateTime.UtcNow, CreatorUserName = "test", ArchivedAt = archived ? DateTime.UtcNow : null };
        var db = GetDbContext();

        db.Projects.Add(project);
        await db.SaveChangesAsync();

        return project;
    }

    protected async Task<ScheduledJob> SeedJobAsync(int? projectId = null, bool isActive = true, bool isExternal = false)
    {
        var job = new ScheduledJob
        {
            Id = Guid.CreateVersion7(),
            ProjectId = projectId ?? ProjectDefaults.DefaultProjectId,
            DisplayName = $"Job {Guid.NewGuid():N}"[..20],
            JobNameInWorker = "TriggerTestJob",
            JobData = "{}",
            ExecuteAt = DateTime.UtcNow.AddDays(30),
            IsActive = isActive,
            IsExternal = isExternal,
            RoutingPattern = "worker.*",
            ConcurrentExecutionPolicy = ConcurrentExecutionPolicy.Skip,
            CreationDate = DateTime.UtcNow,
            CreatorUserName = "test",
        };

        var db = GetDbContext();
        db.ScheduledJobs.Add(job);
        await db.SaveChangesAsync();

        return job;
    }

    /// <summary>A workflow with one task step, in a project.</summary>
    protected async Task<Workflow> SeedWorkflowAsync(int? projectId = null, bool isActive = true)
    {
        var job = await SeedJobAsync(projectId);
        var stepId = Guid.CreateVersion7();

        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            ProjectId = projectId ?? ProjectDefaults.DefaultProjectId,
            Name = $"Wf_{Guid.NewGuid():N}",
            IsActive = isActive,
            TimeoutSeconds = 3600,
            FailureStrategy = WorkflowFailureStrategy.ContinueOnFailure,
            Definition = new WorkflowDefinition
            {
                SchemaVersion = WorkflowDefinition.CurrentSchemaVersion,
                Steps = [new WorkflowStepDefinition { Id = stepId, Key = "work", StepName = "Work", NodeType = WorkflowNodeType.Task, JobId = job.Id }],
                Edges = [],
            }
        };

        var db = GetDbContext();
        db.Workflows.Add(workflow);
        await db.SaveChangesAsync();

        return workflow;
    }

    /// <summary>
    /// A trigger of the workflow. Polling, mail, file and queue triggers are held by <see cref="Instance"/> and not due.
    /// </summary>
    protected async Task<WorkflowTrigger> SeedTriggerAsync(Workflow workflow, WorkflowTriggerKind kind, EventTriggerConfig config, Action<WorkflowTrigger> change = null)
    {
        var trigger = new WorkflowTrigger
        {
            Id = Guid.CreateVersion7(),
            ProjectId = workflow.ProjectId,
            WorkflowId = workflow.Id,
            Name = $"{kind}",
            Kind = kind,
            IsEnabled = true,
            Config = config.ToJson(),
            SourceId = (config as FlowTriggerConfig)?.SourceId,
            RateLimitPerMinute = 60,
            CreationDate = DateTime.UtcNow,
            CreatorUserName = "test",
        };

        if (kind != WorkflowTriggerKind.Flow)
        {
            trigger.LeasedBy = Instance;
            trigger.LeaseExpiresAt = DateTime.UtcNow.AddDays(1);
            trigger.NextCheckAt = DateTime.UtcNow.AddDays(1);
        }

        change?.Invoke(trigger);

        var db = GetDbContext();
        db.WorkflowTriggers.Add(trigger);
        await db.SaveChangesAsync();

        return trigger;
    }

    protected static PollingTriggerConfig HttpPolling(string dedupeKey = null, string condition = null, int interval = 30, int timeoutSeconds = 5)
        => new() { Source = "http", IntervalSeconds = interval, DedupeKey = dedupeKey, Condition = condition, Http = new HttpProbeConfig { Url = "https://status.example.com/api", TimeoutSeconds = timeoutSeconds } };

    protected static FlowTriggerConfig Flow(string type, Guid sourceId, params string[] states) => new() { SourceType = type, SourceId = sourceId, States = [.. states] };

    protected async Task<WorkflowTrigger> ReloadAsync(Guid triggerId)
        => await GetDbContext().WorkflowTriggers.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking().SingleAsync(t => t.Id == triggerId);

    protected async Task<List<WorkflowRun>> RunsOfAsync(Guid triggerId)
        => await GetDbContext().WorkflowRuns.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking().Where(r => r.TriggerId == triggerId).ToListAsync();

    protected async Task<int> FiringCountAsync(Guid triggerId) => await GetDbContext().WorkflowTriggerFirings.CountAsync(f => f.TriggerId == triggerId);

    /// <summary>An occurrence of a job that ended.</summary>
    protected async Task<JobOccurrence> SeedEndedOccurrenceAsync(ScheduledJob job, JobOccurrenceStatus status = JobOccurrenceStatus.Completed, string result = null, string exception = null)
    {
        var id = Guid.CreateVersion7();

        var occurrence = new JobOccurrence
        {
            Id = id,
            CorrelationId = id,
            ProjectId = job.ProjectId,
            JobId = job.Id,
            JobName = job.JobNameInWorker,
            JobDisplayName = job.DisplayName,
            JobVersion = 1,
            Status = status,
            Result = result,
            Exception = exception,
            StartTime = DateTime.UtcNow.AddSeconds(-5),
            EndTime = DateTime.UtcNow,
            DurationMs = 5000,
            CreatedAt = DateTime.UtcNow.AddSeconds(-6),
        };

        var db = GetDbContext();
        db.JobOccurrences.Add(occurrence);
        await db.SaveChangesAsync();

        return occurrence;
    }
}
