using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Features.Workflows.TriggerWorkflow;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Interfaces.Messaging;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Domain;
using Milvaion.Infrastructure.BackgroundServices;
using Milvaion.Infrastructure.Services.Postgres;
using Milvaion.Infrastructure.Telemetry;
using Milvaion.IntegrationTests.TestBase;
using Milvaion.Application.Dtos.ApiKeyDtos;
using Milvaion.Application.Features.ApiKeys.CreateApiKey;
using Milvaion.Application.Utils.Constants;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Milvasoft.Milvaion.Sdk.Models;
using Milvasoft.Milvaion.Sdk.Utils;
using Milvasoft.Milvaion.Sdk.Worker;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using Milvasoft.Milvaion.Sdk.Worker.Http;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Persistence;
using Milvasoft.Milvaion.Sdk.Worker.RabbitMQ;
using System.Collections.Concurrent;
using System.Net.Http.Json;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.BackgroundServices;

/// <summary>
/// Retries of workflow steps with the real worker and offline resilience, which remembers the occurrences it finished.
/// </summary>
public abstract class WorkflowWorkerRetryTests(CustomWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    public enum RetryBy
    {
        Policy,
        MaxStepRetries,
        RetryAfterException,
    }

    /// <summary>
    /// Worker settings of the transport.
    /// </summary>
    protected abstract Task<Dictionary<string, string>> GetTransportSettingsAsync(string workerId);

    protected abstract JobConsumer CreateConsumer(IServiceProvider provider, JobConsumerOptions consumers, OutboxService outbox);

    protected virtual Task WorkerStartedAsync(IServiceProvider provider) => Task.Delay(2000);

    /// <summary>
    /// The status tracker of the test, or null when the host runs it.
    /// </summary>
    protected abstract StatusTrackerService CreateStatusTracker();

    [Theory]
    [InlineData(RetryBy.Policy)]
    [InlineData(RetryBy.MaxStepRetries)]
    [InlineData(RetryBy.RetryAfterException)]
    public async Task StepThatFailsOnce_ShouldRunAgainOnTheSameWorker(RetryBy retryBy)
    {
        var workerId = $"retry-{Guid.NewGuid():N}"[..20];

        await using var provider = await CreateWorkerAsync(workerId);

        var outbox = provider.GetRequiredService<OutboxService>();
        outbox.GetLocalStore().Should().BeOfType<LocalStateStore>("offline resilience must be on");

        using var consumer = CreateConsumer(provider, new JobConsumerOptions { [nameof(FailsOnceJob)] = new JobConsumerConfig { ExecutionTimeoutSeconds = 30, MaxRetries = 0 } }, outbox);

        await consumer.StartAsync(CancellationToken.None);
        await WorkerStartedAsync(provider);

        var job = new ScheduledJob
        {
            Id = Guid.CreateVersion7(),
            ProjectId = 1,
            DisplayName = "Retry",
            JobNameInWorker = nameof(FailsOnceJob),
            WorkerId = workerId,
            RoutingPattern = $"{workerId}.*",
            JobData = $$"""{"retryAfter": {{(retryBy == RetryBy.RetryAfterException ? "true" : "false")}}}""",
            ExecuteAt = DateTime.UtcNow.AddDays(1),
            IsActive = true,
            CreationDate = DateTime.UtcNow,
        };

        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            ProjectId = 1,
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
        dbContext.AddRange(job, workflow);
        await dbContext.SaveChangesAsync();

        var run = await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new TriggerWorkflowCommand { WorkflowId = workflow.Id, Reason = "retry" });

        using var engine = new WorkflowEngineService(_serviceProvider, Options.Create(new WorkflowEngineOptions { Enabled = true, PollingIntervalSeconds = 1, SweepIntervalSeconds = 1 }), _serviceProvider.GetRequiredService<ILoggerFactory>(), null);
        using var tracker = CreateStatusTracker();

        await engine.StartAsync(CancellationToken.None);

        if (tracker != null)
            await tracker.StartAsync(CancellationToken.None);

        var deadline = DateTime.UtcNow.AddSeconds(45);
        var completed = false;

        while (!completed && DateTime.UtcNow < deadline)
        {
            await Task.Delay(300);

            completed = (await GetDbContext().WorkflowRuns.AsNoTracking().FirstAsync(r => r.Id == run.Data.Id)).Status == WorkflowStatus.Completed;
        }

        await engine.StopAsync(CancellationToken.None);

        if (tracker != null)
            await tracker.StopAsync(CancellationToken.None);

        await consumer.StopAsync(CancellationToken.None);

        var occurrence = await GetDbContext().JobOccurrences.AsNoTracking().SingleAsync(o => o.WorkflowRunId == run.Data.Id);

        completed.Should().BeTrue($"the second attempt must run (occurrence: {occurrence.Status}, {occurrence.StepStatus}, {occurrence.Exception})");
        FailsOnceJob.Runs(occurrence.Id).Should().Be(2);
    }

    private async Task<ServiceProvider> CreateWorkerAsync(string workerId)
    {
        var settings = await GetTransportSettingsAsync(workerId);

        settings["Worker:WorkerId"] = workerId;
        settings["Worker:MaxParallelJobs"] = "2";
        settings["Worker:OfflineResilience:Enabled"] = "true";
        settings["Worker:OfflineResilience:LocalStoragePath"] = Directory.CreateTempSubdirectory("milvaion-worker-").FullName;

        var services = new ServiceCollection();

        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Warning));
        services.AddMilvaionWorkerCore(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), requireJobConsumers: true);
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

/// <summary>
/// Over RabbitMQ.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class RabbitMQWorkflowWorkerRetryTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : WorkflowWorkerRetryTests(factory, output)
{
    protected override Task<Dictionary<string, string>> GetTransportSettingsAsync(string workerId) => Task.FromResult(new Dictionary<string, string>
    {
        ["Worker:RabbitMQ:Host"] = _factory.GetRabbitMqHost(),
        ["Worker:RabbitMQ:Port"] = _factory.GetRabbitMqPort().ToString(),
        ["Worker:RabbitMQ:Username"] = "guest",
        ["Worker:RabbitMQ:Password"] = "guest",
        ["Worker:RabbitMQ:VirtualHost"] = "/",
        ["Worker:RabbitMQ:RoutingKeyPattern"] = $"{workerId}.*",
        ["Worker:Redis:ConnectionString"] = _factory.GetRedisConnectionString(),
    });

    protected override JobConsumer CreateConsumer(IServiceProvider provider, JobConsumerOptions consumers, OutboxService outbox)
        => new(provider, provider.GetRequiredService<IOptions<WorkerOptions>>(), Options.Create(consumers), provider.GetRequiredService<ILoggerFactory>().CreateMilvaLogger<JobConsumer>(), outbox);

    protected override StatusTrackerService CreateStatusTracker() => new(_serviceProvider,
                                                                         _serviceProvider.GetRequiredService<ISchedulerStore>(),
                                                                         _serviceProvider.GetRequiredService<IStatsStore>(),
                                                                         _serviceProvider.GetRequiredService<IAlertNotifier>(),
                                                                         _serviceProvider.GetRequiredService<IMessageConsumerTransport>(),
                                                                         Options.Create(new StatusTrackerOptions { Enabled = true, BatchSize = 10, BatchIntervalMs = 300 }),
                                                                         Options.Create(new JobAutoDisableOptions { Enabled = false }),
                                                                         _serviceProvider.GetRequiredService<ILoggerFactory>(),
                                                                         _serviceProvider.GetRequiredService<BackgroundServiceMetrics>());
}

/// <summary>
/// Over the worker gateway and the PostgreSQL transport. Nothing but PostgreSQL is running.
/// </summary>
[Collection(nameof(PostgresTestCollection))]
public class HttpWorkflowWorkerRetryTests(PostgresWebApplicationFactory factory, ITestOutputHelper output) : WorkflowWorkerRetryTests(factory, output), IAsyncLifetime
{
    private WebApplication _proxy;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();

        // The database reset between tests also empties the queue list the host declared at startup.
        await _serviceProvider.GetRequiredService<PostgresTransportMaintenanceService>().DeclareQueuesAsync(CancellationToken.None);
    }

    protected override async Task<Dictionary<string, string>> GetTransportSettingsAsync(string workerId)
    {
        await StartProxyAsync();
        await SeedRootUserAndSuperAdminRoleAsync();

        var admin = await _factory.CreateClient().LoginAsync();
        var created = await (await admin.PostAsJsonAsync($"{GlobalConstant.RoutePrefix}/v1.0/apikeys/apiKey", new CreateApiKeyCommand { Name = workerId })).Content.ReadFromJsonAsync<Response<CreatedApiKeyDto>>();

        var db = GetDbContext();
        var permission = await db.Permissions.FirstOrDefaultAsync(p => p.PermissionGroup == "WorkerGateway" && p.Name == "Connect");

        if (permission == null)
        {
            permission = new Permission { Name = "Connect", NormalizedName = "CONNECT", Description = "d", PermissionGroup = "WorkerGateway", PermissionGroupDescription = "d" };
            db.Permissions.Add(permission);
            await db.SaveChangesAsync();
        }

        db.Add(new MilvaionApiKeyPermissionRelation { MilvaionApiKeyId = created!.Data.Id, PermissionId = permission.Id });
        await db.SaveChangesAsync();
        await _serviceProvider.GetRequiredService<IApiKeyCacheInvalidator>().InvalidateAsync(created.Data.Id);

        return new Dictionary<string, string>
        {
            ["Worker:Transport:Type"] = "Http",
            ["Worker:Http:BaseUrl"] = _proxy.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First(),
            ["Worker:Http:ApiKey"] = created.Data.Key,
            ["Worker:Http:LeaseWaitSeconds"] = "2",
        };
    }

    protected override JobConsumer CreateConsumer(IServiceProvider provider, JobConsumerOptions consumers, OutboxService outbox)
        => new HttpJobConsumer(provider, provider.GetRequiredService<IOptions<WorkerOptions>>(), Options.Create(consumers), provider.GetRequiredService<ILoggerFactory>().CreateMilvaLogger<HttpJobConsumer>(), provider.GetRequiredService<WorkerGatewayClient>(), outbox);

    protected override async Task WorkerStartedAsync(IServiceProvider provider)
    {
        var options = provider.GetRequiredService<IOptions<WorkerOptions>>().Value;
        var registration = new WorkerDiscoveryRequest { WorkerId = options.WorkerId, InstanceId = options.InstanceId, JobTypes = ["FailsOnceJob"], MaxParallelJobs = 2 };

        await provider.GetRequiredService<WorkerGatewayClient>().PublishAsync(WorkerConstant.Queues.WorkerRegistration, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(registration), CancellationToken.None);
    }

    protected override StatusTrackerService CreateStatusTracker() => null;

    /// <summary>
    /// The worker's publishers open their own connections, so the test server needs an address.
    /// </summary>
    private async Task StartProxyAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();

        builder.WebHost.UseUrls("http://127.0.0.1:0");

        _proxy = builder.Build();

        var target = _factory.CreateClient();

        _proxy.Run(async context =>
        {
            using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), context.Request.Path + context.Request.QueryString) { Content = new StreamContent(context.Request.Body) };

            request.Headers.Add("X-ApiKey", context.Request.Headers["X-ApiKey"].ToString());

            if (context.Request.ContentType != null)
                request.Content.Headers.TryAddWithoutValidation("Content-Type", context.Request.ContentType);

            using var response = await target.SendAsync(request, context.RequestAborted);

            context.Response.StatusCode = (int)response.StatusCode;
            context.Response.ContentType = response.Content.Headers.ContentType?.ToString();
            await response.Content.CopyToAsync(context.Response.Body);
        });

        await _proxy.StartAsync();
    }

    public override async Task DisposeAsync()
    {
        if (_proxy != null)
            await _proxy.DisposeAsync();

        await base.DisposeAsync();
    }
}
