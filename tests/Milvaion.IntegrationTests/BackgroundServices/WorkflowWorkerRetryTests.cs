using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Features.Workflows.TriggerWorkflow;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Messaging;
using Milvaion.Application.Interfaces.Redis;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Infrastructure.BackgroundServices;
using Milvaion.Infrastructure.Telemetry;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Milvasoft.Milvaion.Sdk.Utils;
using Milvasoft.Milvaion.Sdk.Worker;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Persistence;
using Milvasoft.Milvaion.Sdk.Worker.RabbitMQ;
using System.Collections.Concurrent;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.BackgroundServices;

/// <summary>
/// Retries of workflow steps with the real worker and offline resilience, which remembers the occurrences it finished.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class WorkflowWorkerRetryTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : BackgroundServiceTestBase(factory, output)
{
    public enum RetryBy
    {
        Policy,
        MaxStepRetries,
        RetryAfterException,
    }

    [Theory]
    [InlineData(RetryBy.Policy)]
    [InlineData(RetryBy.MaxStepRetries)]
    [InlineData(RetryBy.RetryAfterException)]
    public async Task StepThatFailsOnce_ShouldRunAgainOnTheSameWorker(RetryBy retryBy)
    {
        await InitializeAsync();

        var workerId = $"retry-{Guid.NewGuid():N}"[..20];
        var storage = Directory.CreateTempSubdirectory("milvaion-worker-");

        await using var provider = CreateWorker(workerId, storage.FullName);

        var outbox = provider.GetRequiredService<OutboxService>();
        outbox.GetLocalStore().Should().BeOfType<LocalStateStore>("offline resilience must be on");

        using var consumer = new JobConsumer(provider,
                                             provider.GetRequiredService<IOptions<WorkerOptions>>(),
                                             Options.Create(new JobConsumerOptions { [nameof(FailsOnceJob)] = new JobConsumerConfig { ExecutionTimeoutSeconds = 30, MaxRetries = 0 } }),
                                             provider.GetRequiredService<ILoggerFactory>().CreateMilvaLogger<JobConsumer>(),
                                             outbox);

        await consumer.StartAsync(CancellationToken.None);
        await Task.Delay(2000);

        var job = await SeedScheduledJobAsync(nameof(FailsOnceJob));
        await GetDbContext().ScheduledJobs.Where(j => j.Id == job.Id).ExecuteUpdateAsync(s => s.SetProperty(j => j.RoutingPattern, $"{workerId}.*").SetProperty(j => j.JobData, $$"""{"retryAfter": {{(retryBy == RetryBy.RetryAfterException ? "true" : "false")}}}"""));

        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            Name = $"Retry_{Guid.CreateVersion7():N}",
            IsActive = true,
            TimeoutSeconds = 3600,
            MaxStepRetries = retryBy == RetryBy.MaxStepRetries ? 1 : 0,
            MaxRetryAfter = 3,
            Definition = new WorkflowDefinition
            {
                SchemaVersion = WorkflowDefinition.CurrentSchemaVersion,
                Steps = [new WorkflowStepDefinition { Id = Guid.CreateVersion7(), Key = "a", StepName = "A", NodeType = WorkflowNodeType.Task, JobId = job.Id, Policy = retryBy == RetryBy.Policy ? new WorkflowStepPolicy { MaxAttempts = 2, RetryOn = WorkflowRetryOn.Any } : null }],
                Edges = [],
            }
        };

        var dbContext = GetDbContext();
        dbContext.Workflows.Add(workflow);
        await dbContext.SaveChangesAsync();

        var run = await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new TriggerWorkflowCommand { WorkflowId = workflow.Id, Reason = "retry" });

        using var engine = new WorkflowEngineService(_serviceProvider, Options.Create(new WorkflowEngineOptions { Enabled = true, PollingIntervalSeconds = 1 }), _serviceProvider.GetRequiredService<ILoggerFactory>(), null);
        using var tracker = new StatusTrackerService(_serviceProvider,
                                                     _serviceProvider.GetRequiredService<IRedisSchedulerService>(),
                                                     _serviceProvider.GetRequiredService<IRedisStatsService>(),
                                                     _serviceProvider.GetRequiredService<IAlertNotifier>(),
                                                     _serviceProvider.GetRequiredService<IMessageConsumerTransport>(),
                                                     Options.Create(new StatusTrackerOptions { Enabled = true, BatchSize = 10, BatchIntervalMs = 300 }),
                                                     Options.Create(new JobAutoDisableOptions { Enabled = false }),
                                                     _serviceProvider.GetRequiredService<ILoggerFactory>(),
                                                     _serviceProvider.GetRequiredService<BackgroundServiceMetrics>());

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));

        await engine.StartAsync(cts.Token);
        await tracker.StartAsync(cts.Token);

        var completed = await WaitForConditionAsync(async () => (await GetDbContext().WorkflowRuns.AsNoTracking().FirstAsync(r => r.Id == run.Data.Id)).Status == WorkflowStatus.Completed,
                                                    timeout: TimeSpan.FromSeconds(45), pollInterval: TimeSpan.FromMilliseconds(300), cancellationToken: cts.Token);

        await engine.StopAsync(CancellationToken.None);
        await tracker.StopAsync(CancellationToken.None);
        await consumer.StopAsync(CancellationToken.None);

        var occurrence = await GetDbContext().JobOccurrences.AsNoTracking().SingleAsync(o => o.WorkflowRunId == run.Data.Id);

        completed.Should().BeTrue($"the second attempt must run (occurrence: {occurrence.Status}, {occurrence.StepStatus}, {occurrence.Exception})");
        FailsOnceJob.Runs(occurrence.Id).Should().Be(2);
    }

    private ServiceProvider CreateWorker(string workerId, string storagePath)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
        {
            ["Worker:WorkerId"] = workerId,
            ["Worker:MaxParallelJobs"] = "2",
            ["Worker:RabbitMQ:Host"] = _factory.GetRabbitMqHost(),
            ["Worker:RabbitMQ:Port"] = _factory.GetRabbitMqPort().ToString(),
            ["Worker:RabbitMQ:Username"] = "guest",
            ["Worker:RabbitMQ:Password"] = "guest",
            ["Worker:RabbitMQ:VirtualHost"] = "/",
            ["Worker:RabbitMQ:RoutingKeyPattern"] = $"{workerId}.*",
            ["Worker:Redis:ConnectionString"] = _factory.GetRedisConnectionString(),
            ["Worker:OfflineResilience:Enabled"] = "true",
            ["Worker:OfflineResilience:LocalStoragePath"] = storagePath,
        }).Build();

        var services = new ServiceCollection();

        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Warning));
        services.AddMilvaionWorkerCore(configuration, requireJobConsumers: true);
        services.AddTransient<IJobBase, FailsOnceJob>();

        return services.BuildServiceProvider();
    }

    private sealed class FailsOnceJob : IAsyncJob
    {
        private static readonly ConcurrentDictionary<Guid, int> _runs = new();

        public static int Runs(Guid occurrenceId) => _runs.GetValueOrDefault(occurrenceId);

        public Task ExecuteAsync(IJobContext context)
        {
            if (_runs.AddOrUpdate(context.OccurrenceId, 1, (_, count) => count + 1) > 1)
                return Task.CompletedTask;

            throw context.Job.JobData.Contains("true") ? new RetryAfterException(DateTimeOffset.UtcNow.AddSeconds(2)) : new InvalidOperationException("first attempt");
        }
    }
}
