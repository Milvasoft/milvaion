using FluentAssertions;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Milvaion.Api.Grpc;
using Milvaion.Api.Utils;
using Milvaion.Infrastructure.Services.Postgres;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Milvasoft.Milvaion.Sdk.Grpc;
using Milvasoft.Milvaion.Sdk.Models;
using Milvasoft.Milvaion.Sdk.Utils;
using Milvasoft.Milvaion.Sdk.Utils.Kafka;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Core;
using Milvasoft.Milvaion.Sdk.Worker.Grpc;
using Milvasoft.Milvaion.Sdk.Worker.Http;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Milvaion.UnitTests.WorkerSdkTests;

/// <summary>
/// The gRPC worker gateway end to end in memory: the API's gRPC service on a test server, in front of a fake of the
/// gateway service the HTTP gateway uses, and the worker SDK's connection and consumer on the other side of the stream.
/// </summary>
[Trait("SDK Unit Tests", "gRPC transport unit tests.")]
public class GrpcGatewayStreamTests
{
    private const string _workerId = "grpc-worker";

    /// <summary>
    /// Stands in for WorkerGatewayService: hands out queued jobs and records what the worker sends.
    /// </summary>
    private sealed class FakeGateway : IWorkerGatewayOperations
    {
        private readonly SemaphoreSlim _jobArrived = new(0);
        private readonly SemaphoreSlim _cancelled = new(0);
        private readonly ConcurrentQueue<Guid> _cancellations = new();
        private int _outstanding;

        public ConcurrentQueue<GatewayJob> Jobs { get; } = new();

        public ConcurrentQueue<GatewaySettleRequest> Settlements { get; } = new();

        public ConcurrentQueue<JobStatusUpdateMessage> Statuses { get; } = new();

        public ConcurrentQueue<WorkerHeartbeatMessage> Heartbeats { get; } = new();

        public ConcurrentQueue<GatewayLeaseRequest> Leases { get; } = new();

        public ConcurrentQueue<WorkerDiscoveryRequest> Registrations { get; } = new();

        public ConcurrentQueue<GatewayCaller> Callers { get; } = new();

        /// <summary>Instances whose stream ended (ReleaseAsync).</summary>
        public ConcurrentQueue<string> Released { get; } = new();

        public Task ReleaseAsync(GatewayCaller caller, string workerId, string instanceId)
        {
            Released.Enqueue(instanceId);

            return Task.CompletedTask;
        }

        /// <summary>Most jobs handed out and not settled at any time.</summary>
        public int MaxOutstanding { get; private set; }

        public bool Registered { get; set; } = true;

        public int LeaseSeconds => 30;

        public void Enqueue(params GatewayJob[] jobs)
        {
            foreach (var job in jobs)
                Jobs.Enqueue(job);

            _jobArrived.Release(jobs.Length);
        }

        public void Cancel(Guid occurrenceId)
        {
            _cancellations.Enqueue(occurrenceId);
            _cancelled.Release();
        }

        public Task<GatewayRegistration> RegisterAsync(GatewayCaller caller, WorkerDiscoveryRequest registration, CancellationToken cancellationToken)
        {
            Callers.Enqueue(caller);
            Registrations.Enqueue(registration);

            return Task.FromResult(registration.WorkerId == "taken" ? GatewayRegistration.TakenByAnotherProject : GatewayRegistration.Registered);
        }

        public Task<bool> IsRegisteredAsync(GatewayCaller caller, string workerId, CancellationToken cancellationToken) => Task.FromResult(Registered);

        public Task HeartbeatAsync(WorkerHeartbeatMessage heartbeat, CancellationToken cancellationToken)
        {
            Heartbeats.Enqueue(heartbeat);

            return Task.CompletedTask;
        }

        public Task<int> StatusesAsync(GatewayCaller caller, string workerId, List<JobStatusUpdateMessage> messages, CancellationToken cancellationToken)
        {
            foreach (var message in messages)
                Statuses.Enqueue(message);

            return Task.FromResult(messages.Count);
        }

        public Task<int> LogsAsync(GatewayCaller caller, string workerId, List<WorkerLogMessage> logs, CancellationToken cancellationToken) => Task.FromResult(logs.Count);

        public async Task<GatewayLeaseResponse> LeaseAsync(GatewayCaller caller, GatewayLeaseRequest request, CancellationToken cancellationToken)
        {
            Leases.Enqueue(request);

            var response = new GatewayLeaseResponse { LeaseSeconds = LeaseSeconds };
            var deadline = DateTime.UtcNow.AddSeconds(request.WaitSeconds);

            while (true)
            {
                lock (this)
                {
                    while (response.Jobs.Count < request.MaxJobs && Jobs.TryDequeue(out var job))
                    {
                        response.Jobs.Add(job);
                        MaxOutstanding = Math.Max(MaxOutstanding, ++_outstanding);
                    }
                }

                if (response.Jobs.Count > 0 || DateTime.UtcNow >= deadline)
                    return response;

                try
                {
                    await _jobArrived.WaitAsync(TimeSpan.FromMilliseconds(100), cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return response;
                }
            }
        }

        public Task<GatewayRenewResponse> RenewAsync(GatewayCaller caller, GatewayRenewRequest request, CancellationToken cancellationToken)
            => Task.FromResult(new GatewayRenewResponse { Renewed = request.Leases.Count });

        public Task<bool> SettleAsync(GatewayCaller caller, GatewaySettleRequest request, CancellationToken cancellationToken)
        {
            lock (this)
                _outstanding--;

            Settlements.Enqueue(request);

            return Task.FromResult(request.LeaseId != Guid.Empty);
        }

        public Task<int> ExternalRegistrationsAsync(GatewayCaller caller, List<ExternalJobRegistrationMessage> messages, CancellationToken cancellationToken) => Task.FromResult(messages.Count);

        public Task<int> ExternalOccurrencesAsync(GatewayCaller caller, List<ExternalJobOccurrenceMessage> messages, CancellationToken cancellationToken) => Task.FromResult(messages.Count);

        public async Task<GatewayCancellationResponse> CancellationsAsync(GatewayCaller caller, GatewayCancellationRequest request, CancellationToken cancellationToken)
        {
            try
            {
                await _cancelled.WaitAsync(TimeSpan.FromSeconds(request.WaitSeconds), cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return new GatewayCancellationResponse();
            }

            var response = new GatewayCancellationResponse();

            while (_cancellations.TryDequeue(out var id))
                response.OccurrenceIds.Add(id);

            return response;
        }
    }

    /// <summary>
    /// Authenticates every call that carries an X-ApiKey as key 5 of project 3, with the gateway permission.
    /// </summary>
    private sealed class FakeApiKeyHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var key = Request.Headers["X-ApiKey"].ToString();

            if (string.IsNullOrEmpty(key))
                return Task.FromResult(AuthenticateResult.NoResult());

            var claims = new List<Claim>
            {
                new(ApiKeyAuthenticationDefaults.ApiKeyIdClaimName, "5"),
                new(ApiKeyAuthenticationDefaults.ApiKeyProjectIdClaimName, "3")
            };

            if (key != "no-permission")
                claims.Add(new Claim(ClaimTypes.Role, "WorkerGateway.Connect"));

            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name));

            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
        }
    }

    private static async Task<WebApplication> StartServerAsync(FakeGateway gateway, Action<WorkerGatewayGrpcOptions> configure = null)
    {
        var builder = WebApplication.CreateSlimBuilder();

        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();

        builder.Services.AddGrpc();
        builder.Services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, FakeApiKeyHandler>(ApiKeyAuthenticationDefaults.AuthenticationScheme, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<IWorkerGatewayOperations>(gateway);
        builder.Services.Configure<WorkerGatewayGrpcOptions>(o =>
        {
            o.Enabled = true;
            o.LeaseWaitSeconds = 2;
            o.CancellationWaitSeconds = 2;
            configure?.Invoke(o);
        });

        var app = builder.Build();

        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGrpcService<WorkerGatewayGrpcService>();

        await app.StartAsync();

        return app;
    }

    private static WorkerOptions Options(int maxParallelJobs = 2)
    {
        var options = new WorkerOptions
        {
            WorkerId = _workerId,
            MaxParallelJobs = maxParallelJobs,
            Transport = new WorkerTransportSettings { Type = MessageTransportType.Grpc },
            Grpc = new GrpcTransportSettings { Endpoint = "http://localhost", ApiKey = "key", AllowInsecure = true, RequestTimeoutSeconds = 10, ReconnectInitialDelayMs = 50, ReconnectMaxDelaySeconds = 1 }
        };

        options.RegenerateInstanceId();

        return options;
    }

    private static byte[] Registration(WorkerOptions options, string workerId = null)
        => JsonSerializer.SerializeToUtf8Bytes(new WorkerDiscoveryRequest { WorkerId = workerId ?? options.WorkerId, InstanceId = options.InstanceId, JobTypes = [nameof(StreamSlowJob)], MaxParallelJobs = options.MaxParallelJobs });

    private static GatewayJob Job(string type, int delayMs = 0) => new()
    {
        Id = Random.Shared.NextInt64(1, long.MaxValue),
        LeaseId = Guid.NewGuid(),
        OccurrenceId = Guid.NewGuid(),
        Body = JsonSerializer.Serialize(new { id = Guid.NewGuid(), jobNameInWorker = type, jobData = JsonSerializer.Serialize(new { delayMs }) })
    };

    private static async Task WaitUntilAsync(Func<bool> condition, int seconds = 15)
    {
        for (var i = 0; i < seconds * 20 && !condition(); i++)
            await Task.Delay(50);

        condition().Should().BeTrue();
    }

    private static IMilvaLogger Logger => NullLoggerFactory.Instance.CreateMilvaLogger<GrpcGatewayStreamTests>();

    [Fact]
    public async Task Hello_ShouldRegisterTheWorker_WithTheKeysProject_AndBeWelcomed()
    {
        var gateway = new FakeGateway();

        await using var app = await StartServerAsync(gateway);

        var options = Options();

        using var connection = new GrpcGatewayConnection(options, Logger, app.GetTestServer().CreateHandler());

        await connection.PublishAsync(WorkerConstant.Queues.WorkerRegistration, Registration(options), CancellationToken.None);
        await connection.WaitUntilRegisteredAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        connection.IsConnected.Should().BeTrue();
        connection.LeaseSeconds.Should().Be(30);
        gateway.Registrations.Should().ContainSingle().Which.InstanceId.Should().Be(options.InstanceId);
        gateway.Callers.Should().ContainSingle().Which.Should().Be(new GatewayCaller(5, 3));
        gateway.Released.Should().BeEmpty();

        // When the stream ends, what was delivered for the instance and not handed out goes back (RabbitMQ bridge).
        connection.Dispose();

        await WaitUntilAsync(() => gateway.Released.Contains(options.InstanceId));
    }

    [Fact]
    public async Task Requests_ShouldBeAnsweredOnTheStream_AsTheHttpGatewayWouldAnswerThem()
    {
        var gateway = new FakeGateway();

        await using var app = await StartServerAsync(gateway);

        var options = Options();

        using var connection = new GrpcGatewayConnection(options, Logger, app.GetTestServer().CreateHandler());

        await connection.PublishAsync(WorkerConstant.Queues.WorkerRegistration, Registration(options), CancellationToken.None);

        // Status updates are batched, heartbeats and logs go as they are.
        var occurrenceId = Guid.NewGuid();

        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => connection.PublishAsync(WorkerConstant.Queues.StatusUpdates,
            JsonSerializer.SerializeToUtf8Bytes(new JobStatusUpdateMessage { OccurrenceId = occurrenceId, WorkerId = _workerId, InstanceId = options.InstanceId }), CancellationToken.None)));

        await connection.PublishAsync(WorkerConstant.Queues.WorkerHeartbeat, JsonSerializer.SerializeToUtf8Bytes(new WorkerHeartbeatMessage { WorkerId = _workerId, InstanceId = options.InstanceId }), CancellationToken.None);
        await connection.PublishAsync(WorkerConstant.Queues.WorkerLogs, JsonSerializer.SerializeToUtf8Bytes(new WorkerLogBatchMessage { Logs = [] }), CancellationToken.None);

        gateway.Statuses.Should().HaveCount(20);
        gateway.Heartbeats.Should().ContainSingle();

        // A settle whose lease is not held answers false, as the HTTP gateway's 409.
        (await connection.SettleAsync(new GatewaySettleRequest { Id = 1, LeaseId = Guid.NewGuid(), Settlement = GatewaySettlement.Ack }, CancellationToken.None)).Should().BeTrue();
        (await connection.SettleAsync(new GatewaySettleRequest { Id = 2, LeaseId = Guid.Empty, Settlement = GatewaySettlement.Ack }, CancellationToken.None)).Should().BeFalse();
        gateway.Settlements.Should().OnlyContain(s => s.WorkerId == _workerId);

        var renewed = await connection.RenewAsync([new GatewayLease { Id = 1, LeaseId = Guid.NewGuid() }], CancellationToken.None);

        renewed.Renewed.Should().Be(1);

        // Another worker's message is refused, and a registration that is gone answers 403, which makes the worker register again.
        var foreign = () => connection.PublishAsync(WorkerConstant.Queues.WorkerHeartbeat, JsonSerializer.SerializeToUtf8Bytes(new WorkerHeartbeatMessage { WorkerId = "other" }), CancellationToken.None);

        (await foreign.Should().ThrowAsync<WorkerGatewayException>()).Which.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        gateway.Registered = false;

        var refused = () => connection.PublishAsync(WorkerConstant.Queues.WorkerHeartbeat, JsonSerializer.SerializeToUtf8Bytes(new WorkerHeartbeatMessage { WorkerId = _workerId }), CancellationToken.None);

        (await refused.Should().ThrowAsync<WorkerGatewayException>()).Which.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        await connection.PublishAsync(WorkerConstant.Queues.WorkerRegistration, Registration(options), CancellationToken.None);
        gateway.Registrations.Should().HaveCount(2);
    }

    [Fact]
    public async Task Jobs_ShouldBePushedOnlyAgainstCredits_AndSettled()
    {
        var gateway = new FakeGateway();

        await using var app = await StartServerAsync(gateway);

        var options = Options(maxParallelJobs: 2);
        var jobs = Enumerable.Range(0, 6).Select(_ => Job(nameof(StreamSlowJob), 300)).ToArray();

        gateway.Enqueue(jobs);

        await using var provider = new ServiceCollection().AddLogging()
                                                          .AddSingleton<JobExecutor>()
                                                          .AddSingleton<WorkerJobTracker>()
                                                          .AddTransient<IJobBase, StreamSlowJob>()
                                                          .BuildServiceProvider();

        using var connection = new GrpcGatewayConnection(options, Logger, app.GetTestServer().CreateHandler());
        using var consumer = new GrpcJobConsumer(provider,
                                                 Microsoft.Extensions.Options.Options.Create(options),
                                                 Microsoft.Extensions.Options.Options.Create(new JobConsumerOptions { [nameof(StreamSlowJob)] = new JobConsumerConfig { MaxParallelJobs = 2 } }),
                                                 Logger,
                                                 connection);

        await connection.PublishAsync(WorkerConstant.Queues.WorkerRegistration, Registration(options), CancellationToken.None);
        await consumer.StartAsync(CancellationToken.None);

        await WaitUntilAsync(() => gateway.Settlements.Count >= jobs.Length);

        await consumer.StopAsync(CancellationToken.None);

        gateway.Settlements.Select(s => s.Id).Should().BeEquivalentTo(jobs.Select(j => j.Id));
        gateway.Settlements.Should().OnlyContain(s => s.Settlement == GatewaySettlement.Ack);
        gateway.MaxOutstanding.Should().BeLessThanOrEqualTo(2, "the gateway never dispatches more jobs than the worker has free slots");
        gateway.Leases.Should().OnlyContain(l => l.MaxJobs <= 2 && l.WorkerId == _workerId && l.InstanceId == options.InstanceId);
    }

    [Fact]
    public async Task JobTypeAtItsLimit_ShouldBeExcludedFromDispatch()
    {
        var gateway = new FakeGateway();

        await using var app = await StartServerAsync(gateway);

        // The instance has room for three, the type for one.
        var options = Options(maxParallelJobs: 3);

        await using var provider = new ServiceCollection().AddLogging()
                                                          .AddSingleton<JobExecutor>()
                                                          .AddSingleton<WorkerJobTracker>()
                                                          .AddTransient<IJobBase, StreamSlowJob>()
                                                          .BuildServiceProvider();

        using var connection = new GrpcGatewayConnection(options, Logger, app.GetTestServer().CreateHandler());
        using var consumer = new GrpcJobConsumer(provider,
                                                 Microsoft.Extensions.Options.Options.Create(options),
                                                 Microsoft.Extensions.Options.Options.Create(new JobConsumerOptions { [nameof(StreamSlowJob)] = new JobConsumerConfig { MaxParallelJobs = 1 } }),
                                                 Logger,
                                                 connection);

        await connection.PublishAsync(WorkerConstant.Queues.WorkerRegistration, Registration(options), CancellationToken.None);
        await consumer.StartAsync(CancellationToken.None);

        gateway.Enqueue(Job(nameof(StreamSlowJob), 1500));

        await WaitUntilAsync(() => gateway.Leases.Any(l => l.ExcludedJobTypes.Contains(nameof(StreamSlowJob), StringComparer.OrdinalIgnoreCase)));

        await WaitUntilAsync(() => gateway.Settlements.Count == 1);
        await consumer.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Cancellation_ShouldBePushedToTheRunningJob()
    {
        var gateway = new FakeGateway();

        await using var app = await StartServerAsync(gateway);

        var options = Options();
        var job = Job(nameof(StreamSlowJob), 30_000);

        await using var provider = new ServiceCollection().AddLogging()
                                                          .AddSingleton<JobExecutor>()
                                                          .AddSingleton<WorkerJobTracker>()
                                                          .AddTransient<IJobBase, StreamSlowJob>()
                                                          .BuildServiceProvider();

        using var connection = new GrpcGatewayConnection(options, Logger, app.GetTestServer().CreateHandler());
        using var consumer = new GrpcJobConsumer(provider,
                                                 Microsoft.Extensions.Options.Options.Create(options),
                                                 Microsoft.Extensions.Options.Options.Create(new JobConsumerOptions { [nameof(StreamSlowJob)] = new JobConsumerConfig { MaxParallelJobs = 2 } }),
                                                 Logger,
                                                 connection);

        await connection.PublishAsync(WorkerConstant.Queues.WorkerRegistration, Registration(options), CancellationToken.None);
        await consumer.StartAsync(CancellationToken.None);

        gateway.Enqueue(job);

        await WaitUntilAsync(() => StreamSlowJob.Running.ContainsKey(job.OccurrenceId));

        gateway.Cancel(job.OccurrenceId);

        await WaitUntilAsync(() => StreamSlowJob.Cancelled.ContainsKey(job.OccurrenceId), seconds: 10);
        await WaitUntilAsync(() => gateway.Settlements.Any(s => s.Id == job.Id));

        await consumer.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task KeyWithoutPermission_ShouldBeRefused()
    {
        var gateway = new FakeGateway();

        await using var app = await StartServerAsync(gateway);

        var options = Options();

        options.Grpc.ApiKey = "no-permission";

        using var connection = new GrpcGatewayConnection(options, Logger, app.GetTestServer().CreateHandler());

        var ping = () => connection.PingAsync(CancellationToken.None);

        (await ping.Should().ThrowAsync<WorkerGatewayException>()).Which.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        options.Grpc.ApiKey = "key";

        using var allowed = new GrpcGatewayConnection(options, Logger, app.GetTestServer().CreateHandler());

        await allowed.PingAsync(CancellationToken.None);
    }

    [Fact]
    public async Task WorkerIdOfAnotherProject_ShouldEndTheStream_AndTheConnectionKeepsTrying()
    {
        var gateway = new FakeGateway();

        await using var app = await StartServerAsync(gateway);

        var options = Options();

        options.Grpc.RequestTimeoutSeconds = 2;

        using var connection = new GrpcGatewayConnection(options, Logger, app.GetTestServer().CreateHandler());

        var register = () => connection.PublishAsync(WorkerConstant.Queues.WorkerRegistration, Registration(options, "taken"), CancellationToken.None);

        await register.Should().ThrowAsync<TimeoutException>();

        connection.IsConnected.Should().BeFalse();
        gateway.Registrations.Count.Should().BeGreaterThan(1, "the connection tries again with backoff");
    }

    [Fact]
    public async Task ServerDrain_ShouldMakeTheWorkerReconnect_WithItsCreditsAndRunningJobs()
    {
        var hellos = new ConcurrentQueue<Hello>();
        var builder = WebApplication.CreateSlimBuilder();

        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddGrpc();
        builder.Services.AddSingleton(hellos);

        await using var app = builder.Build();

        app.MapGrpcService<DrainingGateway>();

        await app.StartAsync();

        var options = Options();

        using var connection = new GrpcGatewayConnection(options, Logger, app.GetTestServer().CreateHandler(), random: () => 0);

        connection.GrantCredits(4, ["Full"]);

        await connection.PublishAsync(WorkerConstant.Queues.WorkerRegistration, Registration(options), CancellationToken.None);

        await WaitUntilAsync(() => hellos.Count >= 3);

        hellos.Should().OnlyContain(h => h.Credits == 4 && h.ExcludedJobTypes.SequenceEqual(new[] { "Full" }), "credits do not outlive a stream, so every Hello offers the free slots again");

        // The request after a drain goes over the next stream.
        await connection.PublishAsync(WorkerConstant.Queues.WorkerHeartbeat, JsonSerializer.SerializeToUtf8Bytes(new WorkerHeartbeatMessage { WorkerId = _workerId }), CancellationToken.None);
    }

    [Fact]
    public async Task NonGrpcEndpoint_ShouldFallBackToHttp_WhenAllowed()
    {
        var builder = WebApplication.CreateSlimBuilder();

        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();

        await using var app = builder.Build();

        var httpRequests = new ConcurrentQueue<string>();

        // An SPA (or a proxy) answers everything with a page; the HTTP gateway is there.
        app.Run(async context =>
        {
            httpRequests.Enqueue(context.Request.Path);

            if (context.Request.Path.StartsWithSegments("/api/v1/worker-gateway"))
            {
                context.Response.ContentType = "application/json";

                await context.Response.WriteAsync(context.Request.Path.Value.EndsWith("/lease") ? """{"leaseSeconds":30,"jobs":[]}""" : """{"accepted":1}""");

                return;
            }

            context.Response.ContentType = "text/html";

            await context.Response.WriteAsync("<html></html>");
        });

        await app.StartAsync();

        var options = Options();

        options.Grpc.FallbackToHttp = true;
        options.Grpc.FallbackAfterAttempts = 2;

        using var connection = new GrpcGatewayConnection(options, Logger, app.GetTestServer().CreateHandler());

        // The startup check asks the HTTP gateway once the gRPC endpoint answers like a web page.
        await connection.PingAsync(CancellationToken.None);

        connection.GrantCredits(1, []);

        // Waits for a stream that never comes; the fallback registers the worker over HTTP instead.
        await connection.PublishAsync(WorkerConstant.Queues.WorkerRegistration, Registration(options), CancellationToken.None);

        connection.UsesHttpFallback.Should().BeTrue();
        await connection.WaitUntilRegisteredAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        await WaitUntilAsync(() => httpRequests.Any(p => p.EndsWith("/lease")));
        httpRequests.Should().Contain(p => p.EndsWith("/register"));
    }

    /// <summary>
    /// Welcomes every stream and drains it at once, recording the Hellos.
    /// </summary>
    private sealed class DrainingGateway(ConcurrentQueue<Hello> hellos) : WorkerGateway.WorkerGatewayBase
    {
        public override async Task Connect(IAsyncStreamReader<WorkerFrame> requestStream, IServerStreamWriter<GatewayFrame> responseStream, ServerCallContext context)
        {
            await requestStream.MoveNext();

            hellos.Enqueue(requestStream.Current.Hello);

            await responseStream.WriteAsync(new GatewayFrame { Welcome = new Welcome { LeaseSeconds = 10 } });

            // The third stream stays and answers.
            if (hellos.Count >= 3)
            {
                while (await requestStream.MoveNext())
                {
                    if (requestStream.Current.Seq != 0)
                        await responseStream.WriteAsync(new GatewayFrame { Ack = new Ack { Seq = requestStream.Current.Seq, Ok = true } });
                }

                return;
            }

            await responseStream.WriteAsync(new GatewayFrame { Drain = new Drain { Reason = "test" } });

            // The worker closes its side once it has its answers.
            while (await requestStream.MoveNext())
            {
            }
        }
    }

    private sealed class StreamSlowJob : IAsyncJob
    {
        public static readonly ConcurrentDictionary<Guid, byte> Running = new();
        public static readonly ConcurrentDictionary<Guid, byte> Cancelled = new();

        public async Task ExecuteAsync(IJobContext context)
        {
            var delay = JsonDocument.Parse(context.Job.JobData).RootElement.GetProperty("delayMs").GetInt32();

            Running[context.OccurrenceId] = 0;

            try
            {
                await Task.Delay(delay, context.CancellationToken);
            }
            catch (OperationCanceledException)
            {
                Cancelled[context.OccurrenceId] = 0;
                throw;
            }
        }
    }
}
