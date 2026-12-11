using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Models;
using Milvasoft.Milvaion.Sdk.Utils;
using Milvasoft.Milvaion.Sdk.Utils.Kafka;
using Milvasoft.Milvaion.Sdk.Worker;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Core;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using Milvasoft.Milvaion.Sdk.Worker.Http;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using Milvasoft.Milvaion.Sdk.Worker.RabbitMQ;
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Milvaion.UnitTests.WorkerSdkTests;

[Trait("SDK Unit Tests", "HTTP transport unit tests.")]
public class HttpTransportTests
{
    /// <summary>
    /// Answers like the gateway: hands out the queued jobs once and records every request.
    /// </summary>
    private sealed class FakeGateway : HttpMessageHandler
    {
        public ConcurrentQueue<GatewayJob> Jobs { get; } = new();

        public ConcurrentQueue<(string Path, string ApiKey, string Body)> Requests { get; } = new();

        public ConcurrentQueue<HttpStatusCode> Failures { get; } = new();

        public TimeSpan Delay { get; set; }

        /// <summary>Renewals answer that every lease sent is lost.</summary>
        public bool LoseLeases { get; set; }

        public List<GatewaySettleRequest> Settlements => [.. Requests.Where(r => r.Path.EndsWith("/settle")).Select(r => JsonSerializer.Deserialize<GatewaySettleRequest>(r.Body, GatewayJson.Options))];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            var path = request.RequestUri.AbsolutePath;

            Requests.Enqueue((path, request.Headers.GetValues("X-ApiKey").Single(), body));

            if (Delay > TimeSpan.Zero)
                await Task.Delay(Delay, cancellationToken);

            if (Failures.TryDequeue(out var failure))
                return new HttpResponseMessage(failure) { Content = new StringContent("""{"message":"failed"}""") };

            object answer = new GatewayAcceptedResponse { Accepted = 1 };

            if (path.EndsWith("/lease"))
            {
                var response = new GatewayLeaseResponse { LeaseSeconds = 3 };
                var max = JsonSerializer.Deserialize<GatewayLeaseRequest>(body, GatewayJson.Options).MaxJobs;

                while (response.Jobs.Count < max && Jobs.TryDequeue(out var job))
                    response.Jobs.Add(job);

                if (response.Jobs.Count == 0)
                    await Task.Delay(100, cancellationToken);

                answer = response;
            }
            else if (path.EndsWith("/renew"))
            {
                var leases = JsonSerializer.Deserialize<GatewayRenewRequest>(body, GatewayJson.Options).Leases;

                answer = LoseLeases
                    ? new GatewayRenewResponse { Renewed = 0, Lost = [.. leases.Select(l => l.Id)] }
                    : new GatewayRenewResponse { Renewed = leases.Count };
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(answer, answer.GetType(), GatewayJson.Options), Encoding.UTF8, "application/json") };
        }
    }

    private static WorkerOptions Options() => new()
    {
        WorkerId = "http-worker",
        MaxParallelJobs = 2,
        Transport = new WorkerTransportSettings { Type = MessageTransportType.Http },
        Http = new HttpTransportSettings { BaseUrl = "http://milvaion.test/base/", ApiKey = "key" }
    };

    private static GatewayJob Job(string type) => new()
    {
        Id = Random.Shared.NextInt64(1, long.MaxValue),
        LeaseId = Guid.NewGuid(),
        OccurrenceId = Guid.NewGuid(),
        RetryCount = 1,
        Body = JsonSerializer.Serialize(new { id = Guid.NewGuid(), jobNameInWorker = type, jobData = "{}" })
    };

    private static Task<FakeGateway> RunAsync<TJob>(Func<FakeGateway, bool> until, params GatewayJob[] jobs) where TJob : class, IJobBase
        => RunAsync<TJob>(new FakeGateway(), until, jobs);

    private static async Task<FakeGateway> RunAsync<TJob>(FakeGateway gateway, Func<FakeGateway, bool> until, params GatewayJob[] jobs) where TJob : class, IJobBase
    {
        foreach (var job in jobs)
            gateway.Jobs.Enqueue(job);

        var options = Options();

        options.RegenerateInstanceId();

        await using var provider = new ServiceCollection().AddLogging()
                                                          .AddSingleton<JobExecutor>()
                                                          .AddSingleton<WorkerJobTracker>()
                                                          .AddTransient<IJobBase, TJob>()
                                                          .BuildServiceProvider();

        var logger = NullLoggerFactory.Instance.CreateMilvaLogger<HttpTransportTests>();
        using var client = new WorkerGatewayClient(options, logger, gateway);
        using var consumer = new HttpJobConsumer(provider,
                                                 Microsoft.Extensions.Options.Options.Create(options),
                                                 Microsoft.Extensions.Options.Options.Create(new JobConsumerOptions { [typeof(TJob).Name] = new JobConsumerConfig { MaxRetries = 3, BaseRetryDelaySeconds = 5, MaxParallelJobs = 1 } }),
                                                 logger,
                                                 client);

        await client.PublishAsync(WorkerConstant.Queues.WorkerRegistration, "{}"u8.ToArray(), CancellationToken.None);
        await consumer.StartAsync(CancellationToken.None);

        for (var i = 0; i < 100 && !until(gateway); i++)
            await Task.Delay(100);

        await consumer.StopAsync(CancellationToken.None);

        return gateway;
    }

    [Fact]
    public async Task Consumer_ShouldNotLease_BeforeTheWorkerIsRegistered()
    {
        var gateway = new FakeGateway();
        var options = Options();

        options.RegenerateInstanceId();

        await using var provider = new ServiceCollection().AddLogging().AddSingleton<JobExecutor>().AddSingleton<WorkerJobTracker>().BuildServiceProvider();

        var logger = NullLoggerFactory.Instance.CreateMilvaLogger<HttpTransportTests>();
        using var client = new WorkerGatewayClient(options, logger, gateway);
        using var consumer = new HttpJobConsumer(provider, Microsoft.Extensions.Options.Options.Create(options), Microsoft.Extensions.Options.Options.Create(new JobConsumerOptions()), logger, client);

        await consumer.StartAsync(CancellationToken.None);
        await Task.Delay(500);

        gateway.Requests.Should().NotContain(r => r.Path.EndsWith("/lease"), "the gateway answers 403 to a worker that has not registered");

        // Through another client, as the registration publisher has its own.
        using (var publisher = new WorkerGatewayClient(options, logger, gateway))
            await publisher.PublishAsync(WorkerConstant.Queues.WorkerRegistration, "{}"u8.ToArray(), CancellationToken.None);

        for (var i = 0; i < 50 && !gateway.Requests.Any(r => r.Path.EndsWith("/lease")); i++)
            await Task.Delay(100);

        await consumer.StopAsync(CancellationToken.None);

        gateway.Requests.Select(r => r.Path).Should().ContainInOrder("/base/api/v1/worker-gateway/register", "/base/api/v1/worker-gateway/lease");
    }

    [Fact]
    public async Task SuccessfulJob_ShouldBeAcked()
    {
        var job = Job(nameof(HttpOkJob));
        var gateway = await RunAsync<HttpOkJob>(g => g.Settlements.Count > 0, job);

        var settlement = gateway.Settlements.Should().ContainSingle().Subject;

        settlement.Settlement.Should().Be(GatewaySettlement.Ack);
        settlement.Id.Should().Be(job.Id);
        settlement.LeaseId.Should().Be(job.LeaseId);
        settlement.WorkerId.Should().Be("http-worker");
        gateway.Requests.Should().OnlyContain(r => r.ApiKey == "key" && r.Path.StartsWith("/base/api/v1/worker-gateway/"));
    }

    [Fact]
    public async Task FailingJob_ShouldBeRetriedByTheGateway_AndNotAckedAfterwards()
    {
        var gateway = await RunAsync<HttpFailingJob>(g => g.Settlements.Count > 0, Job(nameof(HttpFailingJob)));

        var settlement = gateway.Settlements.Should().ContainSingle().Subject;

        settlement.Settlement.Should().Be(GatewaySettlement.Retry);
        settlement.RetryCount.Should().Be(2);
        settlement.DelaySeconds.Should().Be(10);
    }

    [Fact]
    public async Task FailingJob_ShouldNotBeRetried_WhenTheMessageForbidsIt()
    {
        var job = Job(nameof(HttpFailingJob));

        job.RetryCount = 0;
        job.Body = JsonSerializer.Serialize(new { id = Guid.NewGuid(), jobNameInWorker = nameof(HttpFailingJob), jobData = "{}", maxWorkerRetries = 0 });

        var gateway = await RunAsync<HttpFailingJob>(g => g.Settlements.Count > 0, job);

        gateway.Settlements.Should().ContainSingle().Which.Settlement.Should().Be(GatewaySettlement.DeadLetter);
    }

    [Fact]
    public async Task PermanentFailure_ShouldBeDeadLettered_WithoutTheJobData()
    {
        var gateway = await RunAsync<HttpPermanentJob>(g => g.Settlements.Count > 0, Job(nameof(HttpPermanentJob)));

        var settlement = gateway.Settlements.Should().ContainSingle().Subject;

        settlement.Settlement.Should().Be(GatewaySettlement.DeadLetter);
        settlement.MaxRetries.Should().Be(0);
        settlement.Exception.Should().Contain("no way");
        gateway.Requests.Single(r => r.Path.EndsWith("/settle")).Body.Should().NotContain("jobData");
    }

    [Fact]
    public async Task JobOverItsTypeLimit_ShouldBeGivenBack()
    {
        // The type allows one job, the instance two.
        var gateway = await RunAsync<HttpSlowJob>(g => g.Settlements.Count >= 2, Job(nameof(HttpSlowJob)), Job(nameof(HttpSlowJob)));

        gateway.Settlements.Select(s => s.Settlement).Should().BeEquivalentTo([GatewaySettlement.Requeue, GatewaySettlement.Ack]);
    }

    [Fact]
    public async Task JobDeliveredAgainWhileItRuns_ShouldNotRunTwice_AndSettleWithTheNewLease()
    {
        // Found by the failure-injection suite: a lease that expired during an outage was handed out again to the same
        // instance, which ran the body a second time beside the first.
        var first = Job(nameof(HttpCountingJob));
        var again = new GatewayJob { Id = first.Id, LeaseId = Guid.NewGuid(), OccurrenceId = first.OccurrenceId, RetryCount = first.RetryCount, Redelivered = true, Body = first.Body };

        HttpCountingJob.Runs = 0;

        var gateway = await RunAsync<HttpCountingJob>(g => g.Settlements.Count > 0, first, again);

        HttpCountingJob.Runs.Should().Be(1);

        var settlement = gateway.Settlements.Should().ContainSingle().Subject;

        settlement.Settlement.Should().Be(GatewaySettlement.Ack);
        settlement.LeaseId.Should().Be(again.LeaseId, "the old lease is gone; only the new one can settle the job");
    }

    [Fact]
    public async Task JobWhoseLeaseAnotherInstanceTookOver_ShouldBeCancelled_AndNotSettled()
    {
        // Fencing: the API names the leases that are gone on a renewal; the run is stopped and nothing settles it.
        HttpLeaseLostJob.Cancelled = false;

        var gateway = await RunAsync<HttpLeaseLostJob>(new FakeGateway { LoseLeases = true }, _ => HttpLeaseLostJob.Cancelled, Job(nameof(HttpLeaseLostJob)));

        HttpLeaseLostJob.Cancelled.Should().BeTrue();
        gateway.Settlements.Should().BeEmpty();
        gateway.Requests.Where(r => r.Path.EndsWith("/lease")).Select(r => JsonSerializer.Deserialize<GatewayLeaseRequest>(r.Body, GatewayJson.Options).InstanceId)
               .Should().OnlyContain(id => !string.IsNullOrEmpty(id));
    }

    [Fact]
    public async Task RunningJob_ShouldKeepItsLease()
    {
        var gateway = await RunAsync<HttpSlowJob>(g => g.Settlements.Count > 0, Job(nameof(HttpSlowJob)));

        gateway.Requests.Should().Contain(r => r.Path.EndsWith("/renew"));
    }

    [Fact]
    public async Task Client_ShouldRetryTransientErrors_AndMapALostLease()
    {
        var gateway = new FakeGateway();

        gateway.Failures.Enqueue(HttpStatusCode.ServiceUnavailable);
        gateway.Failures.Enqueue(HttpStatusCode.Conflict);

        using var client = new WorkerGatewayClient(Options(), null, gateway);

        (await client.SettleAsync(new GatewaySettleRequest(), CancellationToken.None)).Should().BeFalse();
        gateway.Requests.Should().HaveCount(2);

        gateway.Failures.Enqueue(HttpStatusCode.Forbidden);

        var refused = () => client.PublishAsync(WorkerConstant.Queues.StatusUpdates, "{}"u8.ToArray(), CancellationToken.None);

        (await refused.Should().ThrowAsync<WorkerGatewayException>()).Which.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData(WorkerConstant.Queues.WorkerRegistration, "register")]
    [InlineData(WorkerConstant.Queues.WorkerHeartbeat, "heartbeat")]
    [InlineData(WorkerConstant.Queues.StatusUpdates, "status/batch")]
    [InlineData(WorkerConstant.Queues.WorkerLogs, "logs")]
    public async Task Client_ShouldMapQueuesToEndpoints(string queue, string endpoint)
    {
        var gateway = new FakeGateway();
        using var client = new WorkerGatewayClient(Options(), null, gateway);

        await client.PublishAsync(queue, "{}"u8.ToArray(), CancellationToken.None);

        gateway.Requests.Single().Path.Should().Be($"/base/api/v1/worker-gateway/{endpoint}");
    }

    [Fact]
    public async Task Client_ShouldSendConcurrentStatusUpdatesTogether()
    {
        var gateway = new FakeGateway { Delay = TimeSpan.FromMilliseconds(200) };
        using var client = new WorkerGatewayClient(Options(), null, gateway);

        await Task.WhenAll(Enumerable.Range(0, 40).Select(i => client.PublishAsync(WorkerConstant.Queues.StatusUpdates, Encoding.UTF8.GetBytes($$"""{"Number":{{i}}}"""), CancellationToken.None)));

        var batches = gateway.Requests.Where(r => r.Path.EndsWith("/status/batch")).Select(r => JsonDocument.Parse(r.Body).RootElement).ToList();

        batches.Should().HaveCountLessThanOrEqualTo(3, "updates that wait while a batch is on its way go out with the next one");
        batches.SelectMany(b => b.EnumerateArray()).Select(e => e.GetProperty("Number").GetInt32()).Should().BeEquivalentTo(Enumerable.Range(0, 40));
    }

    [Fact]
    public async Task Client_ShouldFailEveryStatusUpdateOfARefusedBatch()
    {
        var gateway = new FakeGateway();

        for (var i = 0; i < 3; i++)
            gateway.Failures.Enqueue(HttpStatusCode.ServiceUnavailable);

        using var client = new WorkerGatewayClient(Options(), null, gateway);

        var act = () => client.PublishAsync(WorkerConstant.Queues.StatusUpdates, "{}"u8.ToArray(), CancellationToken.None);

        // The caller stores it locally and sends it later.
        await act.Should().ThrowAsync<WorkerGatewayException>();
        (await client.PublishAsync(WorkerConstant.Queues.StatusUpdates, "{}"u8.ToArray(), CancellationToken.None).ContinueWith(t => t.IsCompletedSuccessfully)).Should().BeTrue();
    }

    [Theory]
    [InlineData(null, "key")]
    [InlineData("ftp://host", "key")]
    [InlineData("https://host", "")]
    public void Settings_ShouldBeValidated(string baseUrl, string apiKey)
    {
        var options = Options();

        options.Http = new HttpTransportSettings { BaseUrl = baseUrl, ApiKey = apiKey };

        var action = () => new WorkerGatewayClient(options, null);

        action.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void HttpWorker_ShouldRegisterNoRedis_EvenWithADefaultRedisSetting()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
        {
            ["Worker:WorkerId"] = "http-worker",
            ["Worker:Transport:Type"] = "Http",
            ["Worker:Http:BaseUrl"] = "http://localhost",
            ["Worker:Http:ApiKey"] = "key",
            ["Worker:Redis:ConnectionString"] = "redis:6379"
        }).Build();

        var services = new ServiceCollection();

        services.AddLogging();
        services.AddMilvaionWorkerCore(configuration, requireJobConsumers: true);

        using var provider = services.BuildServiceProvider();

        provider.GetService<StackExchange.Redis.IConnectionMultiplexer>().Should().BeNull();
        provider.GetService<WorkerGatewayClient>().Should().NotBeNull();
        provider.GetRequiredService<IOptions<WorkerOptions>>().Value.UsesHttp.Should().BeTrue();

        // External schedulers send their events through the gateway too.
        var externalScheduler = () => new ServiceCollection().AddLogging().AddMilvaionWorkerCore(configuration, requireJobConsumers: false);

        externalScheduler.Should().NotThrow();
    }

    private sealed class HttpOkJob : IAsyncJob
    {
        public Task ExecuteAsync(IJobContext context) => Task.CompletedTask;
    }

    private sealed class HttpFailingJob : IAsyncJob
    {
        public Task ExecuteAsync(IJobContext context) => throw new InvalidOperationException("boom");
    }

    private sealed class HttpPermanentJob : IAsyncJob
    {
        public Task ExecuteAsync(IJobContext context) => throw new PermanentJobException("no way");
    }

    private sealed class HttpCountingJob : IAsyncJob
    {
        public static int Runs;

        public async Task ExecuteAsync(IJobContext context)
        {
            Interlocked.Increment(ref Runs);
            await Task.Delay(1000, context.CancellationToken);
        }
    }

    private sealed class HttpLeaseLostJob : IAsyncJob
    {
        public static volatile bool Cancelled;

        public async Task ExecuteAsync(IJobContext context)
        {
            try
            {
                await Task.Delay(8000, context.CancellationToken);
            }
            catch (OperationCanceledException)
            {
                Cancelled = true;
                throw;
            }
        }
    }

    private sealed class HttpSlowJob : IAsyncJob
    {
        public Task ExecuteAsync(IJobContext context) => Task.Delay(2500, context.CancellationToken);
    }
}
