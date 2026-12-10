using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Infrastructure.Services.Postgres;
using Milvaion.Infrastructure.Services.RabbitMQ.Gateway;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Milvasoft.Milvaion.Sdk.Models;
using Milvasoft.Milvaion.Sdk.Utils;
using Moq;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace Milvaion.UnitTests.WorkerSdkTests;

/// <summary>
/// The worker gateway bridged to RabbitMQ (HTTP and gRPC workers of an API on the RabbitMQ transport), on a fake broker.
/// </summary>
[Trait("SDK Unit Tests", "gRPC transport unit tests.")]
public class RabbitMQWorkerGatewayTests
{
    private const string _workerId = "Mail-Worker";
    private const string _instanceId = "mail-worker-1";
    private const string _sendQueue = "scheduled_jobs_queue.mail-worker.send.wildcard";
    private const string _reportQueue = "scheduled_jobs_queue.mail-worker.report.wildcard";

    private static readonly GatewayCaller _caller = new(5, 3);

    private sealed record Published(string Exchange, string RoutingKey, byte[] Body, IDictionary<string, object> Headers);

    private sealed class FakeChannel(Func<GatewayDelivery, Task> deliver) : IGatewayBrokerChannel
    {
        private ulong _tag;

        public bool IsOpen { get; set; } = true;

        public List<(IReadOnlyCollection<string> Queues, ushort Prefetch)> Consumes { get; } = [];

        public int Stops { get; private set; }

        public bool Consuming { get; private set; }

        public ConcurrentQueue<ulong> Acks { get; } = new();

        public ConcurrentQueue<(ulong Tag, bool Requeue)> Nacks { get; } = new();

        public Task ConsumeAsync(IReadOnlyCollection<string> queues, ushort prefetch, CancellationToken cancellationToken)
        {
            Consumes.Add((queues, prefetch));
            Consuming = true;
            return Task.CompletedTask;
        }

        public Task StopConsumingAsync(CancellationToken cancellationToken)
        {
            Stops++;
            Consuming = false;
            return Task.CompletedTask;
        }

        public Task AckAsync(ulong deliveryTag, CancellationToken cancellationToken)
        {
            Acks.Enqueue(deliveryTag);
            return Task.CompletedTask;
        }

        public Task NackAsync(ulong deliveryTag, bool requeue, CancellationToken cancellationToken)
        {
            Nacks.Enqueue((deliveryTag, requeue));
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            IsOpen = false;
            return ValueTask.CompletedTask;
        }

        /// <summary>The broker pushes a job message to the consumer.</summary>
        public async Task<ulong> PushAsync(string queue, Guid occurrenceId, int retryCount = 0, bool redelivered = false, Guid? jobId = null)
        {
            var tag = Interlocked.Increment(ref _tag);
            var body = JsonSerializer.SerializeToUtf8Bytes(new { Id = jobId ?? Guid.NewGuid(), DisplayName = "d", JobNameInWorker = "SendJob", JobData = "{}" });
            var headers = new Dictionary<string, object> { ["OccurrenceId"] = occurrenceId.ToString(), ["JobType"] = "SendJob" };

            if (retryCount > 0)
                headers["x-retry-count"] = retryCount;

            await deliver(new GatewayDelivery(tag, queue, redelivered, body, occurrenceId.ToString(), headers));

            return tag;
        }
    }

    private sealed class FakeBroker : IGatewayBroker
    {
        public List<(string Queue, string RoutingPattern)> Declared { get; } = [];

        public ConcurrentQueue<Published> Published { get; } = new();

        public List<FakeChannel> Channels { get; } = [];

        public FakeChannel Channel => Channels[^1];

        public Task DeclareJobQueuesAsync(IReadOnlyCollection<(string Queue, string RoutingPattern)> queues, CancellationToken cancellationToken)
        {
            Declared.AddRange(queues);
            return Task.CompletedTask;
        }

        public Task PublishAsync(string exchange, string routingKey, byte[] body, IDictionary<string, object> headers, string correlationId, CancellationToken cancellationToken)
        {
            Published.Enqueue(new Published(exchange, routingKey, body, headers));
            return Task.CompletedTask;
        }

        public Task<IGatewayBrokerChannel> OpenChannelAsync(Func<GatewayDelivery, Task> onDelivery, CancellationToken cancellationToken)
        {
            var channel = new FakeChannel(onDelivery);

            Channels.Add(channel);

            return Task.FromResult<IGatewayBrokerChannel>(channel);
        }

        public IEnumerable<Published> To(string routingKey) => Published.Where(p => p.RoutingKey == routingKey);
    }

    private sealed class FakeDirectory : IWorkerGatewayDirectory
    {
        public GatewayRegistration Binding { get; set; } = GatewayRegistration.Registered;

        /// <summary>Occurrences of the worker in the caller's project, with their job ids.</summary>
        public ConcurrentDictionary<Guid, Guid> Occurrences { get; } = new();

        public Task<GatewayRegistration> BindAsync(GatewayCaller caller, WorkerDiscoveryRequest registration, CancellationToken cancellationToken) => Task.FromResult(Binding);

        public Task<bool> IsRegisteredAsync(GatewayCaller caller, string workerId, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<Dictionary<Guid, GatewayOccurrence>> GetAllowedOccurrencesAsync(GatewayCaller caller, string workerId, List<Guid> occurrenceIds, CancellationToken cancellationToken)
            => Task.FromResult(occurrenceIds.Where(Occurrences.ContainsKey).ToDictionary(id => id, id => new GatewayOccurrence(id, Occurrences[id], JobOccurrenceStatus.Running)));

        public Task<GatewayCancellationResponse> CancellationsAsync(GatewayCaller caller, GatewayCancellationRequest request, CancellationToken cancellationToken) => Task.FromResult(new GatewayCancellationResponse());

        public Guid NewOccurrence()
        {
            var id = Guid.NewGuid();

            Occurrences[id] = Guid.NewGuid();

            return id;
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public FakeBroker Broker { get; } = new();

        public FakeDirectory Directory { get; } = new();

        public Mock<IWorkerStore> Store { get; } = new();

        public DateTime Now { get; set; } = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

        public RabbitMQWorkerGatewayService Gateway { get; }

        public Fixture(RabbitMQGatewayOptions options = null)
        {
            Gateway = new RabbitMQWorkerGatewayService(Broker, Directory, Options.Create(options ?? new RabbitMQGatewayOptions { LeaseSeconds = 30 }), NullLoggerFactory.Instance, Store.Object, null, startSweeper: false)
            {
                UtcNow = () => Now
            };
        }

        public Task<GatewayRegistration> RegisterAsync(Dictionary<string, string> patterns = null)
            => Gateway.RegisterAsync(_caller, new WorkerDiscoveryRequest
            {
                WorkerId = _workerId,
                InstanceId = _instanceId,
                JobTypes = ["SendJob", "ReportJob"],
                RoutingPatterns = patterns ?? new Dictionary<string, string> { ["SendJob"] = "mail-worker.send.*", ["ReportJob"] = "mail-worker.report.*" }
            }, CancellationToken.None);

        public Task<GatewayLeaseResponse> LeaseAsync(int maxJobs = 2, int waitSeconds = 0, CancellationToken cancellationToken = default, params string[] excluded)
            => Gateway.LeaseAsync(_caller, new GatewayLeaseRequest { WorkerId = _workerId, InstanceId = _instanceId, MaxJobs = maxJobs, WaitSeconds = waitSeconds, ExcludedJobTypes = [.. excluded] }, cancellationToken);

        public Task<bool> SettleAsync(GatewayJob job, GatewaySettlement settlement, int retryCount = 0, int delaySeconds = 0, string exception = null, JobOccurrenceStatus status = JobOccurrenceStatus.Failed)
            => Gateway.SettleAsync(_caller, new GatewaySettleRequest
            {
                WorkerId = _workerId,
                Id = job.Id,
                LeaseId = job.LeaseId,
                Settlement = settlement,
                RetryCount = retryCount,
                MaxRetries = 3,
                DelaySeconds = delaySeconds,
                Exception = exception,
                Status = status
            }, CancellationToken.None);

        /// <summary>
        /// A request that finds nothing opens the instance's channel and consumes; the broker delivers the messages; the
        /// next request takes them.
        /// </summary>
        public async Task<GatewayLeaseResponse> LeaseWithAsync(int maxJobs, params Guid[] occurrences)
        {
            if (Broker.Channels.Count == 0 || !Broker.Channel.IsOpen)
                (await LeaseAsync(maxJobs)).Jobs.Should().BeEmpty();

            foreach (var occurrence in occurrences)
                await Broker.Channel.PushAsync(_sendQueue, occurrence);

            return await LeaseAsync(maxJobs);
        }

        public ValueTask DisposeAsync() => Gateway.DisposeAsync();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
            await Task.Delay(10);

        condition().Should().BeTrue();
    }

    #region Registration

    [Fact]
    public async Task Register_DeclaresTheQueuesADirectWorkerWould_AndPassesTheRegistrationOn()
    {
        await using var fixture = new Fixture();

        (await fixture.RegisterAsync()).Should().Be(GatewayRegistration.Registered);

        fixture.Broker.Declared.Should().BeEquivalentTo([(_sendQueue, "mail-worker.send.*"), (_reportQueue, "mail-worker.report.*")]);

        var registration = JsonSerializer.Deserialize<WorkerDiscoveryRequest>(fixture.Broker.To(WorkerConstant.Queues.WorkerRegistration).Single().Body);

        registration.InstanceId.Should().Be(_instanceId);
        registration.RoutingPatterns.Should().ContainKey("SendJob").WhoseValue.Should().Be("mail-worker.send.*");
    }

    [Theory]
    [InlineData("other-worker.send.*")]
    [InlineData("mail-worker.#")]
    [InlineData("mail-worker.se*nd.*")]
    [InlineData("#")]
    [InlineData(null)]
    public async Task Register_ReplacesPatternsThatReachBeyondTheWorker(string pattern)
    {
        await using var fixture = new Fixture();

        await fixture.RegisterAsync(new Dictionary<string, string> { ["SendJob"] = pattern });

        fixture.Broker.Declared.Should().Contain((_sendQueue, "mail-worker.send.*"), "a worker consumes only its own jobs");
        fixture.Broker.Declared.Should().NotContain(d => !d.RoutingPattern.StartsWith("mail-worker.", StringComparison.Ordinal) || d.RoutingPattern.Contains('#'));

        JsonSerializer.Deserialize<WorkerDiscoveryRequest>(fixture.Broker.To(WorkerConstant.Queues.WorkerRegistration).Single().Body)
                      .RoutingPatterns["SendJob"].Should().Be("mail-worker.send.*", "the scheduler routes by what the gateway consumes");
    }

    [Fact]
    public async Task Register_OfAWorkerIdOfAnotherProject_DeclaresAndPublishesNothing()
    {
        await using var fixture = new Fixture();

        fixture.Directory.Binding = GatewayRegistration.TakenByAnotherProject;

        (await fixture.RegisterAsync()).Should().Be(GatewayRegistration.TakenByAnotherProject);

        fixture.Broker.Declared.Should().BeEmpty();
        fixture.Broker.Published.Should().BeEmpty();
    }

    [Fact]
    public async Task Heartbeat_IsPassedOn_AndRegistersTheInstanceAgain_WhenTheSchedulerForgotIt()
    {
        await using var fixture = new Fixture();

        await fixture.RegisterAsync();

        var known = new CachedWorker { WorkerId = _workerId, Instances = [new WorkerInstance { InstanceId = _instanceId }] };

        fixture.Store.Setup(s => s.GetWorkerAsync(_workerId, It.IsAny<CancellationToken>())).ReturnsAsync(known);

        var heartbeat = new WorkerHeartbeatMessage { WorkerId = _workerId, InstanceId = _instanceId };

        await fixture.Gateway.HeartbeatAsync(heartbeat, CancellationToken.None);

        fixture.Broker.To(WorkerConstant.Queues.WorkerHeartbeat).Should().ContainSingle();
        fixture.Broker.To(WorkerConstant.Queues.WorkerRegistration).Should().ContainSingle("the scheduler knows the instance");

        // Forgotten (Redis lost its data): the next check registers it again, as a direct worker does.
        fixture.Store.Setup(s => s.GetWorkerAsync(_workerId, It.IsAny<CancellationToken>())).ReturnsAsync((CachedWorker)null);
        fixture.Now = fixture.Now.AddMinutes(1);

        await fixture.Gateway.HeartbeatAsync(heartbeat, CancellationToken.None);

        fixture.Broker.To(WorkerConstant.Queues.WorkerRegistration).Should().HaveCount(2);
    }

    #endregion

    #region Leases and credits

    [Fact]
    public async Task Lease_ConsumesTheWorkersQueues_WithAPrefetchOfItsCredits_AndHandsTheJobOut()
    {
        await using var fixture = new Fixture();

        await fixture.RegisterAsync();

        var occurrence = fixture.Directory.NewOccurrence();
        var response = await fixture.LeaseWithAsync(3, occurrence);

        var consume = fixture.Broker.Channel.Consumes.Single();

        consume.Prefetch.Should().Be(3, "the broker never pushes more than the worker has credits for");
        consume.Queues.Should().BeEquivalentTo([_sendQueue, _reportQueue]);
        fixture.Broker.Channel.Consuming.Should().BeFalse("consumers run only while a request waits");

        var job = response.Jobs.Should().ContainSingle().Subject;

        job.OccurrenceId.Should().Be(occurrence);
        job.Body.Should().Contain("SendJob");
        response.LeaseSeconds.Should().Be(30);
    }

    [Fact]
    public async Task Lease_LeavesOutTheJobTypesAtTheirLimit()
    {
        await using var fixture = new Fixture();

        await fixture.RegisterAsync();

        var leasing = fixture.LeaseAsync(2, waitSeconds: 1, excluded: "ReportJob");

        await WaitUntilAsync(() => fixture.Broker.Channels.Count > 0 && fixture.Broker.Channel.Consuming);

        fixture.Broker.Channel.Consumes.Single().Queues.Should().Equal(_sendQueue);

        (await leasing).Jobs.Should().BeEmpty();
    }

    [Fact]
    public async Task Lease_NeverHandsOutMoreThanAsked_AndKeepsTheRestForTheNextRequest()
    {
        await using var fixture = new Fixture();

        await fixture.RegisterAsync();

        var first = fixture.Directory.NewOccurrence();
        var second = fixture.Directory.NewOccurrence();

        (await fixture.LeaseWithAsync(1, first, second)).Jobs.Should().ContainSingle().Which.OccurrenceId.Should().Be(first);

        (await fixture.LeaseAsync(1)).Jobs.Should().ContainSingle().Which.OccurrenceId.Should().Be(second);

        fixture.Broker.Channel.Nacks.Should().BeEmpty();
    }

    [Fact]
    public async Task JobOfAnotherProject_IsFailedAndDeadLettered_InsteadOfHandedOut()
    {
        await using var fixture = new Fixture();

        await fixture.RegisterAsync();

        var foreign = Guid.NewGuid();
        var leasing = fixture.LeaseAsync(2, waitSeconds: 1);

        await WaitUntilAsync(() => fixture.Broker.Channels.Count > 0 && fixture.Broker.Channel.Consuming);

        var tag = await fixture.Broker.Channel.PushAsync(_sendQueue, foreign);

        (await leasing).Jobs.Should().BeEmpty();

        fixture.Broker.Channel.Acks.Should().Equal(tag);
        JsonSerializer.Deserialize<JobStatusUpdateMessage>(fixture.Broker.To(WorkerConstant.Queues.StatusUpdates).Single().Body).Status.Should().Be(JobOccurrenceStatus.Failed);
        fixture.Broker.To(WorkerConstant.DeadLetterRoutingKey).Single().Exchange.Should().Be(WorkerConstant.DeadLetterExchangeName);
    }

    [Fact]
    public async Task Lease_ThatIsCancelled_KeepsWhatArrived_ForTheNextRequest()
    {
        await using var fixture = new Fixture();

        await fixture.RegisterAsync();

        using var cancellation = new CancellationTokenSource();

        var leasing = fixture.LeaseAsync(2, waitSeconds: 5, cancellationToken: cancellation.Token);

        await WaitUntilAsync(() => fixture.Broker.Channels.Count > 0 && fixture.Broker.Channel.Consuming);

        await cancellation.CancelAsync();

        (await leasing).Jobs.Should().BeEmpty();

        var occurrence = fixture.Directory.NewOccurrence();

        // Arrives after the request gave up: a consumer may still deliver until it is cancelled.
        await fixture.Broker.Channel.PushAsync(_sendQueue, occurrence);

        (await fixture.LeaseAsync(2)).Jobs.Should().ContainSingle().Which.OccurrenceId.Should().Be(occurrence);
    }

    #endregion

    #region Settlement

    [Fact]
    public async Task Settle_AcksOrRequeues_AndOnlyOnce()
    {
        await using var fixture = new Fixture();

        await fixture.RegisterAsync();

        var jobs = (await fixture.LeaseWithAsync(2, fixture.Directory.NewOccurrence(), fixture.Directory.NewOccurrence())).Jobs;

        jobs.Should().HaveCount(2);

        (await fixture.SettleAsync(jobs[0], GatewaySettlement.Ack)).Should().BeTrue();
        (await fixture.SettleAsync(jobs[0], GatewaySettlement.Ack)).Should().BeFalse("the job is not held any more");
        (await fixture.SettleAsync(jobs[1], GatewaySettlement.Requeue)).Should().BeTrue();

        fixture.Broker.Channel.Acks.Should().Equal(1UL);
        fixture.Broker.Channel.Nacks.Should().Equal((2UL, true));
    }

    [Fact]
    public async Task Settle_WithAnotherLeaseOrProject_IsRefused()
    {
        await using var fixture = new Fixture();

        await fixture.RegisterAsync();

        var job = (await fixture.LeaseWithAsync(1, fixture.Directory.NewOccurrence())).Jobs.Single();

        (await fixture.Gateway.SettleAsync(_caller, new GatewaySettleRequest { WorkerId = _workerId, Id = job.Id, LeaseId = Guid.NewGuid() }, CancellationToken.None)).Should().BeFalse();
        (await fixture.Gateway.SettleAsync(new GatewayCaller(5, 99), new GatewaySettleRequest { WorkerId = _workerId, Id = job.Id, LeaseId = job.LeaseId }, CancellationToken.None)).Should().BeFalse();
        (await fixture.Gateway.SettleAsync(_caller, new GatewaySettleRequest { WorkerId = "other", Id = job.Id, LeaseId = job.LeaseId }, CancellationToken.None)).Should().BeFalse();
        (await fixture.SettleAsync(job, (GatewaySettlement)(-1))).Should().BeFalse();

        fixture.Broker.Channel.Acks.Should().BeEmpty();
        (await fixture.SettleAsync(job, GatewaySettlement.Ack)).Should().BeTrue();
    }

    [Fact]
    public async Task Retry_RepublishesToTheJobsQueue_WithTheRetryCount_ThenAcks()
    {
        await using var fixture = new Fixture();

        await fixture.RegisterAsync();

        var job = (await fixture.LeaseWithAsync(1, fixture.Directory.NewOccurrence())).Jobs.Single();

        (await fixture.SettleAsync(job, GatewaySettlement.Retry, retryCount: 2, delaySeconds: 0)).Should().BeTrue();

        await WaitUntilAsync(() => !fixture.Broker.Channel.Acks.IsEmpty);

        var retry = fixture.Broker.To(_sendQueue).Single();

        retry.Exchange.Should().BeEmpty("a direct worker republishes to its queue through the default exchange");
        retry.Headers["x-retry-count"].Should().Be(2);
        retry.Headers["MaxRetries"].Should().Be(3);
        retry.Headers["CorrelationId"].Should().Be(job.OccurrenceId.ToString());
        Encoding.UTF8.GetString(retry.Body).Should().Be(job.Body);
    }

    [Fact]
    public async Task DeadLetter_PublishesTheFailedJobToTheDeadLetterExchange_ThenAcks()
    {
        await using var fixture = new Fixture();

        await fixture.RegisterAsync();

        var job = (await fixture.LeaseWithAsync(1, fixture.Directory.NewOccurrence())).Jobs.Single();

        (await fixture.SettleAsync(job, GatewaySettlement.DeadLetter, retryCount: 3, exception: "boom", status: JobOccurrenceStatus.TimedOut)).Should().BeTrue();

        var dead = fixture.Broker.To(WorkerConstant.DeadLetterRoutingKey).Single();
        var message = JsonSerializer.Deserialize<DlqJobMessage>(dead.Body);

        dead.Exchange.Should().Be(WorkerConstant.DeadLetterExchangeName);
        message.Exception.Should().Be("boom");
        message.Status.Should().Be(JobOccurrenceStatus.TimedOut);
        message.JobNameInWorker.Should().Be("SendJob");
        dead.Headers["x-retry-count"].Should().Be(3);
        fixture.Broker.Channel.Acks.Should().ContainSingle();
    }

    #endregion

    #region Leases expiring, connections ending

    [Fact]
    public async Task Renewal_KeepsTheJob_AndAnUnrenewedLeaseGoesBackToTheQueue()
    {
        await using var fixture = new Fixture();

        await fixture.RegisterAsync();

        var jobs = (await fixture.LeaseWithAsync(2, fixture.Directory.NewOccurrence(), fixture.Directory.NewOccurrence())).Jobs;

        fixture.Now = fixture.Now.AddSeconds(20);

        (await fixture.Gateway.RenewAsync(_caller, new GatewayRenewRequest { WorkerId = _workerId, Leases = [new GatewayLease { Id = jobs[0].Id, LeaseId = jobs[0].LeaseId }] }, CancellationToken.None))
            .Renewed.Should().Be(1);

        fixture.Now = fixture.Now.AddSeconds(20);

        await fixture.Gateway.SweepAsync();

        fixture.Broker.Channel.Nacks.Should().Equal((2UL, true));

        var renewal = await fixture.Gateway.RenewAsync(_caller, new GatewayRenewRequest
        {
            WorkerId = _workerId,
            Leases = [.. jobs.Select(j => new GatewayLease { Id = j.Id, LeaseId = j.LeaseId })]
        }, CancellationToken.None);

        renewal.Renewed.Should().Be(1);
        renewal.Lost.Should().Equal(jobs[1].Id);
        (await fixture.SettleAsync(jobs[1], GatewaySettlement.Ack)).Should().BeFalse();
    }

    [Fact]
    public async Task ClosedChannel_LosesItsJobs_AndTheNextLeaseOpensANewOne()
    {
        await using var fixture = new Fixture();

        await fixture.RegisterAsync();

        var job = (await fixture.LeaseWithAsync(1, fixture.Directory.NewOccurrence())).Jobs.Single();

        // The broker closed the channel: its unacknowledged messages are back in the queue.
        fixture.Broker.Channel.IsOpen = false;

        (await fixture.SettleAsync(job, GatewaySettlement.Ack)).Should().BeFalse();
        (await fixture.Gateway.RenewAsync(_caller, new GatewayRenewRequest { WorkerId = _workerId, Leases = [new GatewayLease { Id = job.Id, LeaseId = job.LeaseId }] }, CancellationToken.None))
            .Lost.Should().Equal(job.Id);

        await fixture.Gateway.SweepAsync();

        (await fixture.LeaseWithAsync(1, fixture.Directory.NewOccurrence())).Jobs.Should().ContainSingle();
        fixture.Broker.Channels.Should().HaveCount(2);
    }

    [Fact]
    public async Task StreamEnd_PutsBackWhatWasDeliveredButNotHandedOut()
    {
        await using var fixture = new Fixture();

        await fixture.RegisterAsync();

        var jobs = (await fixture.LeaseWithAsync(1, fixture.Directory.NewOccurrence(), fixture.Directory.NewOccurrence())).Jobs;

        jobs.Should().ContainSingle();

        await fixture.Gateway.ReleaseAsync(_caller, _workerId, _instanceId);

        fixture.Broker.Channel.Nacks.Should().Equal((2UL, true));
        (await fixture.SettleAsync(jobs[0], GatewaySettlement.Ack)).Should().BeTrue("a held job stays held until its lease expires");
    }

    [Fact]
    public async Task UnclaimedMessages_GoBackAfterAWhile()
    {
        await using var fixture = new Fixture(new RabbitMQGatewayOptions { LeaseSeconds = 30, UnclaimedReleaseSeconds = 5 });

        await fixture.RegisterAsync();

        await fixture.LeaseWithAsync(1, fixture.Directory.NewOccurrence(), fixture.Directory.NewOccurrence());

        await fixture.Gateway.SweepAsync();
        fixture.Broker.Channel.Nacks.Should().BeEmpty();

        fixture.Now = fixture.Now.AddSeconds(6);

        await fixture.Gateway.SweepAsync();
        fixture.Broker.Channel.Nacks.Should().Equal((2UL, true));
    }

    [Fact]
    public async Task IdleInstance_ClosesItsChannel()
    {
        await using var fixture = new Fixture();

        await fixture.RegisterAsync();

        var job = (await fixture.LeaseWithAsync(1, fixture.Directory.NewOccurrence())).Jobs.Single();

        await fixture.SettleAsync(job, GatewaySettlement.Ack);

        fixture.Now = fixture.Now.AddMinutes(5);

        await fixture.Gateway.SweepAsync();

        fixture.Broker.Channel.IsOpen.Should().BeFalse();
    }

    #endregion

    #region Reports

    [Fact]
    public async Task Statuses_ArePassedOn_ForTheWorkersOccurrences_AndFencedForAnotherInstance()
    {
        await using var fixture = new Fixture();

        await fixture.RegisterAsync();

        var held = fixture.Directory.NewOccurrence();
        var free = fixture.Directory.NewOccurrence();

        await fixture.LeaseWithAsync(1, held);

        var accepted = await fixture.Gateway.StatusesAsync(_caller, _workerId,
        [
            new JobStatusUpdateMessage { OccurrenceId = held, InstanceId = _instanceId, Status = JobOccurrenceStatus.Running },
            new JobStatusUpdateMessage { OccurrenceId = held, InstanceId = "mail-worker-2", Status = JobOccurrenceStatus.Running },
            new JobStatusUpdateMessage { OccurrenceId = free, InstanceId = "mail-worker-2", Status = JobOccurrenceStatus.Completed },
            new JobStatusUpdateMessage { OccurrenceId = Guid.NewGuid(), InstanceId = _instanceId, Status = JobOccurrenceStatus.Completed }
        ], CancellationToken.None);

        accepted.Should().Be(2);

        var published = fixture.Broker.To(WorkerConstant.Queues.StatusUpdates).Select(p => JsonSerializer.Deserialize<JobStatusUpdateMessage>(p.Body)).ToList();

        published.Select(p => (p.OccurrenceId, p.InstanceId)).Should().BeEquivalentTo([(held, _instanceId), (free, "mail-worker-2")]);
        published.Should().OnlyContain(p => p.JobId == fixture.Directory.Occurrences[p.OccurrenceId], "the job id is the occurrence's own");
    }

    [Fact]
    public async Task Logs_OfTheWorkersOccurrences_GoOutInOneBatch()
    {
        await using var fixture = new Fixture();

        var occurrence = fixture.Directory.NewOccurrence();

        var accepted = await fixture.Gateway.LogsAsync(_caller, _workerId,
        [
            new WorkerLogMessage { OccurrenceId = occurrence, Log = new OccurrenceLog { Message = "a" } },
            new WorkerLogMessage { OccurrenceId = Guid.NewGuid(), Log = new OccurrenceLog { Message = "b" } }
        ], CancellationToken.None);

        accepted.Should().Be(1);
        JsonSerializer.Deserialize<WorkerLogBatchMessage>(fixture.Broker.To(WorkerConstant.Queues.WorkerLogs).Single().Body).Logs.Should().ContainSingle();
    }

    #endregion

    [Theory]
    [InlineData("SendEmailJob", "email-worker", "email-worker.sendemail.*")]
    [InlineData("Report", "Email-Worker", "email-worker.report.*")]
    public void DefaultPattern_IsTheOneADirectWorkerGenerates(string jobType, string workerId, string expected)
    {
        RabbitMQWorkerGatewayService.DefaultPattern(jobType, workerId).Should().Be(expected);
        RabbitMQWorkerGatewayService.QueueName(expected).Should().Be($"{WorkerConstant.Queues.Jobs}.{expected.Replace("*", "wildcard")}");
    }
}
