using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Features.Workflows.TriggerWorkflow;
using Milvaion.Application.Interfaces.Workflows;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Infrastructure.BackgroundServices;
using Milvaion.Infrastructure.Services.Postgres;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Milvasoft.Milvaion.Sdk.Utils;
using RabbitMQ.Client;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.BackgroundServices;

/// <summary>
/// Several engine instances on the same runs: they claim, release and take over runs, and publish every step once.
/// </summary>
public abstract class WorkflowEngineMultiInstanceTests(CustomWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const int _runCount = 12;

    /// <summary>
    /// Makes the worker's queue exist, so that its jobs can be published.
    /// </summary>
    protected abstract Task DeclareWorkerQueueAsync(string workerId);

    /// <summary>
    /// Messages published to the worker's queue.
    /// </summary>
    protected abstract Task<long> CountPublishedAsync(string workerId);

    private WorkflowEngineService CreateEngine(int claimSeconds = 5) => new(_serviceProvider,
                                                                            Options.Create(new WorkflowEngineOptions { Enabled = true, PollingIntervalSeconds = 1, SweepIntervalSeconds = 2, ClaimSeconds = claimSeconds, BatchSize = 5 }),
                                                                            LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Warning).AddProvider(_logs)),
                                                                            null);

    private readonly CapturedLogs _logs = new();

    private sealed class CapturedLogs : ILoggerProvider, ILogger
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Lines { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
            => Lines.Enqueue($"{DateTime.UtcNow:HH:mm:ss.fff} {logLevel} {formatter(state, exception)} {exception}");

        public void Dispose()
        {
        }
    }

    [Fact]
    public async Task TwoEngines_OneStoppedHalfway_ShouldFinishEveryRun_AndPublishEveryStepOnce()
    {
        var workerId = $"multi-{Guid.NewGuid():N}"[..20];

        await DeclareWorkerQueueAsync(workerId);

        var workflow = await SeedWorkflowAsync(workerId, 3);
        var runIds = new List<Guid>();

        for (var i = 0; i < _runCount; i++)
            runIds.Add((await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new TriggerWorkflowCommand { WorkflowId = workflow.Id, Reason = "multi" })).Data.Id);

        var first = CreateEngine();
        var second = CreateEngine();

        await first.StartAsync(CancellationToken.None);
        await second.StartAsync(CancellationToken.None);

        using var worker = new CancellationTokenSource();
        var completedSteps = 0;
        var working = Task.Run(async () =>
        {
            while (!worker.IsCancellationRequested)
            {
                completedSteps += await CompleteDispatchedStepsAsync(runIds);
                await Task.Delay(100);
            }
        });

        // Stopped while it holds claims, without waiting: its runs come back when the claims expire.
        while (completedSteps < _runCount)
            await Task.Delay(50);

        using (var stopped = new CancellationTokenSource())
        {
            await stopped.CancelAsync();
            await first.StopAsync(stopped.Token);
        }

        var deadline = DateTime.UtcNow.AddSeconds(90);
        var finished = 0;

        while (DateTime.UtcNow < deadline && (finished = await GetDbContext().WorkflowRuns.CountAsync(r => runIds.Contains(r.Id) && r.Status == WorkflowStatus.Completed)) < _runCount)
            await Task.Delay(300);

        await worker.CancelAsync();
        await working;
        await second.StopAsync(CancellationToken.None);

        var states = await GetDbContext().WorkflowRuns.Where(r => runIds.Contains(r.Id)).Select(r => $"{r.Status} {r.ClaimedBy} {r.ClaimExpiresAt:HH:mm:ss} {r.NextEvaluationAt:HH:mm:ss} {r.EvaluatedAt:HH:mm:ss} {r.Error} | " + string.Join(",", r.StepOccurrences.Select(o => $"{o.StepStatus}/{o.Status}"))).ToListAsync();

        finished.Should().Be(_runCount, $"completed {completedSteps} steps, now {DateTime.UtcNow:HH:mm:ss}: {string.Join(Environment.NewLine, states)}{Environment.NewLine}{string.Join(Environment.NewLine, _logs.Lines.Take(30))}");

        var db = GetDbContext();
        var occurrenceIds = await db.JobOccurrences.Where(o => runIds.Contains(o.WorkflowRunId.Value)).Select(o => o.Id).ToListAsync();
        var dispatchLogs = await db.JobOccurrenceLogs.Where(l => occurrenceIds.Contains(l.OccurrenceId) && l.Category == "WorkflowEngine" && l.Message.Contains("dispatched")).GroupBy(l => l.OccurrenceId).Select(g => g.Count()).ToListAsync();

        occurrenceIds.Should().HaveCount(_runCount * 3);
        dispatchLogs.Should().HaveCount(_runCount * 3).And.OnlyContain(count => count == 1, "every step is dispatched once");
        (await CountPublishedAsync(workerId)).Should().Be(_runCount * 3, "every step is published once");

        var stepRuns = await db.WorkflowStepRuns.Where(s => runIds.Contains(s.RunId)).ToListAsync();
        stepRuns.Should().HaveCount(_runCount * 3).And.OnlyContain(s => s.Status == WorkflowStepStatus.Completed && s.PublishedAt != null && s.OccurrenceId != null);

        (await db.WorkflowRuns.Where(r => runIds.Contains(r.Id)).AnyAsync(r => r.ClaimedBy != null || r.NextEvaluationAt != null)).Should().BeFalse("finished runs are released");
    }

    [Fact]
    public async Task RunClaimedByAStoppedInstance_ShouldWaitForTheClaim_AndPublishWhatItCommittedButDidNotPublish()
    {
        var workerId = $"dead-{Guid.NewGuid():N}"[..20];

        await DeclareWorkerQueueAsync(workerId);

        var workflow = await SeedWorkflowAsync(workerId, 1);
        var runId = (await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new TriggerWorkflowCommand { WorkflowId = workflow.Id, Reason = "dead" })).Data.Id;
        var db = GetDbContext();
        var occurrence = await db.JobOccurrences.SingleAsync(o => o.WorkflowRunId == runId);
        var claimEnds = DateTime.UtcNow.AddSeconds(4);

        // What an instance leaves when it stops after the commit of a pass and before the publish.
        await db.WorkflowRuns.Where(r => r.Id == runId).ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, WorkflowStatus.Running)
                                                                                .SetProperty(r => r.StartTime, DateTime.UtcNow)
                                                                                .SetProperty(r => r.ClaimedBy, "stopped-instance")
                                                                                .SetProperty(r => r.ClaimExpiresAt, claimEnds)
                                                                                .SetProperty(r => r.NextEvaluationAt, (DateTime?)null));
        await db.JobOccurrences.Where(o => o.Id == occurrence.Id).ExecuteUpdateAsync(s => s.SetProperty(o => o.StepStatus, WorkflowStepStatus.Running).SetProperty(o => o.LastHeartbeat, DateTime.UtcNow));
        db.WorkflowStepRuns.Add(new WorkflowStepRun { Id = Guid.CreateVersion7(), ProjectId = 1, RunId = runId, StepId = occurrence.WorkflowStepId.Value, StepKey = "s0", Status = WorkflowStepStatus.Running, OccurrenceId = occurrence.Id, UpdatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var engine = CreateEngine();

        await engine.StartAsync(CancellationToken.None);

        // The other instance's claim is respected while it lasts.
        while (DateTime.UtcNow < claimEnds.AddSeconds(-1))
        {
            (await CountPublishedAsync(workerId)).Should().Be(0);
            await Task.Delay(300);
        }

        var deadline = DateTime.UtcNow.AddSeconds(30);

        while (DateTime.UtcNow < deadline && await CountPublishedAsync(workerId) == 0)
            await Task.Delay(300);

        await CompleteDispatchedStepsAsync([runId]);

        while (DateTime.UtcNow < deadline && (await GetDbContext().WorkflowRuns.SingleAsync(r => r.Id == runId)).Status != WorkflowStatus.Completed)
            await Task.Delay(300);

        await engine.StopAsync(CancellationToken.None);

        (await CountPublishedAsync(workerId)).Should().Be(1);
        (await GetDbContext().WorkflowRuns.SingleAsync(r => r.Id == runId)).Status.Should().Be(WorkflowStatus.Completed);
    }

    [Fact]
    public async Task RunOfAnEarlierVersion_WithoutStepRuns_ShouldBeTakenUpAndFinished()
    {
        var workerId = $"old-{Guid.NewGuid():N}"[..20];

        await DeclareWorkerQueueAsync(workerId);

        var workflow = await SeedWorkflowAsync(workerId, 2);
        var db = GetDbContext();
        var runId = Guid.CreateVersion7();
        var now = DateTime.UtcNow;

        // A run as 1.x or an earlier 2.0 preview left it: the first step done, no engine fields, no step runs.
        db.WorkflowRuns.Add(new WorkflowRun { Id = runId, ProjectId = 1, WorkflowId = workflow.Id, WorkflowVersion = workflow.Version, CorrelationId = runId, Status = WorkflowStatus.Running, StartTime = now, CreatedAt = now });

        foreach (var (step, index) in workflow.Definition.Steps.Select((s, i) => (s, i)))
        {
            db.JobOccurrences.Add(new JobOccurrence
            {
                Id = Guid.CreateVersion7(),
                ProjectId = 1,
                WorkflowRunId = runId,
                WorkflowStepId = step.Id,
                JobId = step.JobId.Value,
                CorrelationId = runId,
                Status = index == 0 ? JobOccurrenceStatus.Completed : JobOccurrenceStatus.Queued,
                StepStatus = index == 0 ? WorkflowStepStatus.Completed : WorkflowStepStatus.Pending,
                EndTime = index == 0 ? now : null,
                CreatedAt = now,
            });
        }

        await db.SaveChangesAsync();

        var engine = CreateEngine();
        await engine.StartAsync(CancellationToken.None);

        var deadline = DateTime.UtcNow.AddSeconds(30);

        while (DateTime.UtcNow < deadline && (await GetDbContext().WorkflowRuns.SingleAsync(r => r.Id == runId)).Status != WorkflowStatus.Completed)
        {
            await CompleteDispatchedStepsAsync([runId]);
            await Task.Delay(300);
        }

        await engine.StopAsync(CancellationToken.None);

        (await GetDbContext().WorkflowRuns.SingleAsync(r => r.Id == runId)).Status.Should().Be(WorkflowStatus.Completed);
        (await CountPublishedAsync(workerId)).Should().Be(1, "only the step that had not run is published");
        (await GetDbContext().WorkflowStepRuns.CountAsync(s => s.RunId == runId && s.Status == WorkflowStepStatus.Completed)).Should().Be(2);
    }

    /// <summary>
    /// What the worker and the status tracker do: dispatched steps complete, and the engine is told.
    /// </summary>
    private async Task<int> CompleteDispatchedStepsAsync(List<Guid> runIds)
    {
        var db = GetDbContext();
        var dispatched = await db.JobOccurrences.Where(o => runIds.Contains(o.WorkflowRunId.Value) && o.StepStatus == WorkflowStepStatus.Running && o.Status == JobOccurrenceStatus.Queued)
                                                .Select(o => new { o.Id, o.WorkflowRunId })
                                                .ToListAsync();

        if (dispatched.Count == 0)
            return 0;

        var ids = dispatched.ConvertAll(o => o.Id);

        await db.JobOccurrences.Where(o => ids.Contains(o.Id)).ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, JobOccurrenceStatus.Completed)
                                                                                    .SetProperty(o => o.StepStatus, WorkflowStepStatus.Completed)
                                                                                    .SetProperty(o => o.EndTime, DateTime.UtcNow));

        await _serviceProvider.GetRequiredService<IWorkflowEngineSignal>().RunsChangedAsync([.. dispatched.Select(o => o.WorkflowRunId.Value).Distinct()]);

        return dispatched.Count;
    }

    private async Task<Workflow> SeedWorkflowAsync(string workerId, int stepCount)
    {
        var db = GetDbContext();
        var job = new ScheduledJob
        {
            Id = Guid.CreateVersion7(),
            ProjectId = 1,
            DisplayName = "Multi",
            JobNameInWorker = "MultiJob",
            WorkerId = workerId,
            RoutingPattern = $"{workerId}.*",
            JobData = "{}",
            ExecuteAt = DateTime.UtcNow.AddDays(1),
            IsActive = true,
            CreationDate = DateTime.UtcNow,
        };

        var steps = Enumerable.Range(0, stepCount).Select(i => new WorkflowStepDefinition { Id = Guid.CreateVersion7(), Key = $"s{i}", StepName = $"S{i}", NodeType = WorkflowNodeType.Task, JobId = job.Id, Order = i }).ToList();

        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            ProjectId = 1,
            Name = $"Multi_{Guid.CreateVersion7():N}",
            IsActive = true,
            TimeoutSeconds = 3600,
            Version = 1,
            Definition = new WorkflowDefinition
            {
                SchemaVersion = WorkflowDefinition.CurrentSchemaVersion,
                Steps = steps,
                Edges = [.. steps.Zip(steps.Skip(1), (a, b) => new WorkflowEdgeDefinition { SourceStepId = a.Id, TargetStepId = b.Id })],
            }
        };

        db.AddRange(job, workflow);
        await db.SaveChangesAsync();

        return workflow;
    }
}

/// <summary>
/// With Redis coordination and RabbitMQ.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class RedisWorkflowEngineMultiInstanceTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : WorkflowEngineMultiInstanceTests(factory, output)
{
    private async Task<IChannel> OpenChannelAsync()
    {
        var connection = await new ConnectionFactory { HostName = _factory.GetRabbitMqHost(), Port = _factory.GetRabbitMqPort(), UserName = "guest", Password = "guest" }.CreateConnectionAsync();

        return await connection.CreateChannelAsync();
    }

    protected override async Task DeclareWorkerQueueAsync(string workerId)
    {
        await using var channel = await OpenChannelAsync();

        await channel.ExchangeDeclareAsync(WorkerConstant.ExchangeName, "topic", durable: true);
        await channel.QueueDeclareAsync(workerId, durable: false, exclusive: false, autoDelete: false);
        await channel.QueueBindAsync(workerId, WorkerConstant.ExchangeName, $"{workerId}.*");
    }

    protected override async Task<long> CountPublishedAsync(string workerId)
    {
        await using var channel = await OpenChannelAsync();

        return (await channel.QueueDeclarePassiveAsync(workerId)).MessageCount;
    }
}

/// <summary>
/// With PostgreSQL coordination and transport, and nothing else.
/// </summary>
[Collection(nameof(PostgresTestCollection))]
public class PostgresWorkflowEngineMultiInstanceTests(PostgresWebApplicationFactory factory, ITestOutputHelper output) : WorkflowEngineMultiInstanceTests(factory, output)
{
    private PostgresMessageQueue Queue => _serviceProvider.GetRequiredService<PostgresMessageQueue>();

    protected override Task DeclareWorkerQueueAsync(string workerId) => Queue.DeclareAsync([PostgresMessageQueue.JobQueue(1, workerId)], CancellationToken.None);

    protected override async Task<long> CountPublishedAsync(string workerId)
        => (await Queue.GetDepthsAsync(PostgresMessageQueue.JobQueue(1, workerId), CancellationToken.None)).Sum(d => d.Ready + d.Leased);
}
