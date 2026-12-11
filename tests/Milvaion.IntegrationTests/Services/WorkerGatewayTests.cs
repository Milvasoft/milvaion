using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Ai;
using Milvaion.Application.Dtos.ApiKeyDtos;
using Milvaion.Application.Features.ApiKeys.CreateApiKey;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Interfaces.Messaging;
using Milvaion.Application.Interfaces.Ai;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Application.Utils.Constants;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Infrastructure.Services.Postgres;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Milvasoft.Milvaion.Sdk.Models;
using Milvasoft.Milvaion.Sdk.Utils;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.Services;

/// <summary>
/// The worker gateway on a host that uses nothing but PostgreSQL.
/// </summary>
[Collection(nameof(PostgresTestCollection))]
public class WorkerGatewayTests(PostgresWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _workerId = "gw-worker";
    private const string _gatewayUrl = $"{GlobalConstant.RoutePrefix}/v1.0/worker-gateway";

    private GatewayCaller _alpha;
    private GatewayCaller _beta;

    private WorkerGatewayService Gateway => _serviceProvider.GetRequiredService<WorkerGatewayService>();

    private PostgresMessageQueue Queue => _serviceProvider.GetRequiredService<PostgresMessageQueue>();

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();

        // The database reset between tests also empties the queue list the host declared at startup.
        await _serviceProvider.GetRequiredService<PostgresTransportMaintenanceService>().DeclareQueuesAsync(CancellationToken.None);

        var db = GetDbContext();
        var beta = new Project { Slug = "gw-beta", Name = "Beta", CreationDate = DateTime.UtcNow, CreatorUserName = GlobalConstant.SystemUsername };

        db.Projects.Add(beta);
        await db.SaveChangesAsync();

        var alphaKey = new MilvaionApiKey { ProjectId = 1, Name = "alpha", MaskedKey = "mk_****", KeyVersion = 1 };
        var betaKey = new MilvaionApiKey { ProjectId = beta.Id, Name = "beta", MaskedKey = "mk_****", KeyVersion = 1 };

        db.AddRange(alphaKey, betaKey);
        await db.SaveChangesAsync();

        _alpha = new GatewayCaller(alphaKey.Id, 1);
        _beta = new GatewayCaller(betaKey.Id, beta.Id);
    }

    private static WorkerDiscoveryRequest Registration(string workerId = _workerId) => new() { WorkerId = workerId, InstanceId = $"{workerId}-1", JobTypes = ["GwJob"], MaxParallelJobs = 4 };

    private async Task<JobOccurrence> SeedOccurrenceAsync(int projectId, JobOccurrenceStatus status = JobOccurrenceStatus.Running, string jobData = "{}", string jobType = "GwJob")
    {
        var db = GetDbContext();
        var job = new ScheduledJob
        {
            Id = Guid.CreateVersion7(),
            ProjectId = projectId,
            DisplayName = "Gateway job",
            JobNameInWorker = jobType,
            WorkerId = _workerId,
            JobData = jobData,
            ExecuteAt = DateTime.UtcNow,
            IsActive = true,
            CreationDate = DateTime.UtcNow
        };

        var occurrence = new JobOccurrence
        {
            Id = Guid.CreateVersion7(),
            ProjectId = projectId,
            JobId = job.Id,
            JobName = job.JobNameInWorker,
            Status = status,
            CreatedAt = DateTime.UtcNow,
            CreationDate = DateTime.UtcNow
        };

        occurrence.CorrelationId = occurrence.Id;

        db.AddRange(job, occurrence);
        await db.SaveChangesAsync();

        return occurrence;
    }

    private Task<bool> EnqueueAsync(GatewayCaller caller, JobOccurrence occurrence, string jobType = "GwJob", string jobData = "{}")
        => Queue.PublishAsync(PostgresMessageQueue.JobQueue(caller.ProjectId, _workerId),
                              Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new { id = occurrence.JobId, displayName = "Gateway job", jobNameInWorker = jobType, jobData })),
                              new Dictionary<string, string> { ["JobType"] = jobType }, occurrence.JobId.ToString(), occurrence.Id.ToString(), 0, CancellationToken.None);

    private Task<GatewayLeaseResponse> LeaseAsync(GatewayCaller caller, int waitSeconds = 0, params string[] excluded)
        => Gateway.LeaseAsync(caller, new GatewayLeaseRequest { WorkerId = _workerId, MaxJobs = 10, WaitSeconds = waitSeconds, ExcludedJobTypes = [.. excluded] }, CancellationToken.None);

    private Task<GatewayLeaseResponse> LeaseAsInstanceAsync(GatewayCaller caller, string instanceId, int waitSeconds = 0)
        => Gateway.LeaseAsync(caller, new GatewayLeaseRequest { WorkerId = _workerId, InstanceId = instanceId, MaxJobs = 10, WaitSeconds = waitSeconds }, CancellationToken.None);

    private Task<int> ReportAsync(GatewayCaller caller, JobOccurrence occurrence, string instanceId, JobOccurrenceStatus status = JobOccurrenceStatus.Running)
        => Gateway.StatusesAsync(caller, _workerId, [new JobStatusUpdateMessage
        {
            OccurrenceId = occurrence.Id,
            JobId = occurrence.JobId,
            WorkerId = _workerId,
            InstanceId = instanceId,
            Status = status,
            MessageTimestamp = DateTime.UtcNow
        }], CancellationToken.None);

    private Task<bool> SettleAsync(GatewayCaller caller, GatewayLease job, GatewaySettlement settlement, int retryCount = 0, int delaySeconds = 0, string exception = null)
        => Gateway.SettleAsync(caller, new GatewaySettleRequest
        {
            WorkerId = _workerId,
            Id = job.Id,
            LeaseId = job.LeaseId,
            Settlement = settlement,
            RetryCount = retryCount,
            MaxRetries = 3,
            DelaySeconds = delaySeconds,
            Exception = exception
        }, CancellationToken.None);

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, int seconds = 20)
    {
        var watch = Stopwatch.StartNew();

        while (!await condition() && watch.Elapsed < TimeSpan.FromSeconds(seconds))
            await Task.Delay(200);
    }

    [Fact]
    public async Task Host_StartsWithoutRedis_AndReportsHealthy()
    {
        _factory.Services.GetService<StackExchange.Redis.IConnectionMultiplexer>().Should().BeNull();

        var response = await _factory.CreateClient().GetAsync($"{GlobalConstant.RoutePrefix}/v1.0/healthcheck/ready");

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Register_DeclaresTheQueue_AndReachesTheWorkerRegistry()
    {
        (await Gateway.RegisterAsync(_alpha, Registration(), CancellationToken.None)).Should().Be(GatewayRegistration.Registered);

        (await Gateway.IsRegisteredAsync(_alpha, "GW-Worker", CancellationToken.None)).Should().BeTrue();
        (await Gateway.IsRegisteredAsync(_alpha, "other", CancellationToken.None)).Should().BeFalse();
        (await Queue.GetDepthsAsync(PostgresMessageQueue.JobQueue(1, _workerId), CancellationToken.None)).Should().ContainSingle();

        var workers = _serviceProvider.GetRequiredService<IWorkerStore>();

        using (_serviceProvider.GetRequiredService<Application.Interfaces.IProjectContext>().EnterSystemScope())
        {
            CachedWorker worker = null;
            await WaitUntilAsync(async () => (worker = await workers.GetWorkerAsync(_workerId)) != null);
            worker.JobNames.Should().Equal("GwJob");
        }
    }

    [Fact]
    public async Task GatewayWorkers_ServeTheProjectOfTheirKey_InTheListCoverageAndMovePlan()
    {
        (await Gateway.RegisterAsync(_alpha, Registration("gw-alpha"), CancellationToken.None)).Should().Be(GatewayRegistration.Registered);
        (await Gateway.RegisterAsync(_beta, Registration("gw-beta"), CancellationToken.None)).Should().Be(GatewayRegistration.Registered);

        var workers = _serviceProvider.GetRequiredService<IWorkerStore>();
        var projects = _serviceProvider.GetRequiredService<Application.Interfaces.IProjectContext>();

        using (projects.EnterSystemScope())
            await WaitUntilAsync(async () => (await workers.GetAllWorkersAsync()).Count(w => w.WorkerId.StartsWith("gw-")) == 2);

        async Task<List<string>> ListIn(int projectId)
        {
            using (projects.EnterProjectScope(projectId))
            {
                var response = await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new Application.Features.Workers.GetWorkerList.GetWorkerListQuery());

                return [.. response.Data.Select(w => $"{w.WorkerId}:{w.ConnectsThrough}:{w.ProjectSlug}")];
            }
        }

        (await ListIn(1)).Should().Contain("gw-alpha:Gateway:default").And.NotContain(w => w.StartsWith("gw-beta"));
        (await ListIn(_beta.ProjectId)).Should().Contain("gw-beta:Gateway:gw-beta").And.NotContain(w => w.StartsWith("gw-alpha"));

        using (projects.EnterProjectScope(_beta.ProjectId))
        {
            (await workers.GetWorkerAsync("gw-alpha")).Should().BeNull("a job of beta cannot be assigned to alpha's gateway worker");
            (await workers.RemoveWorkerAsync("gw-alpha")).Should().BeFalse();
        }

        // A job of beta on alpha's gateway worker waits forever: coverage says so.
        var db = GetDbContext();
        var job = new ScheduledJob { Id = Guid.CreateVersion7(), ProjectId = 1, DisplayName = "Alpha job", JobNameInWorker = "GwJob", WorkerId = "gw-alpha", JobData = "{}", ExecuteAt = DateTime.UtcNow.AddDays(1), IsActive = false, CreationDate = DateTime.UtcNow };
        var betaJob = new ScheduledJob { Id = Guid.CreateVersion7(), ProjectId = _beta.ProjectId, DisplayName = "Beta job", JobNameInWorker = "GwJob", WorkerId = "gw-alpha", JobData = "{}", ExecuteAt = DateTime.UtcNow.AddDays(1), IsActive = false, CreationDate = DateTime.UtcNow };
        db.AddRange(job, betaJob);
        await db.SaveChangesAsync();

        using (projects.EnterProjectScope(_beta.ProjectId))
        {
            var coverage = (await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new Application.Features.Workers.GetWorkerCoverage.GetWorkerCoverageQuery())).Data;

            coverage.Unserved.Should().ContainSingle(u => u.WorkerId == "gw-alpha" && u.Reason == "GatewayOfAnotherProject" && u.ProjectSlug == "default" && u.Jobs == 1);
        }

        using (projects.EnterProjectScope(1))
        {
            var coverage = (await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new Application.Features.Workers.GetWorkerCoverage.GetWorkerCoverageQuery())).Data;

            coverage.Served.Should().Contain("gw-alpha");
            coverage.Unserved.Should().BeEmpty();
        }

        // Moving alpha's job to beta is allowed, with a warning that no worker of beta serves it.
        var administration = _serviceProvider.GetRequiredService<Application.Interfaces.IProjectAdministration>();
        var request = new Application.Dtos.ProjectDtos.ProjectMoveRequest { SourceProjectId = 1, TargetProjectId = _beta.ProjectId, JobIds = [job.Id] };

        Application.Dtos.ProjectDtos.ProjectMovePlanDto plan;

        using (projects.EnterSystemScope())
            plan = Application.Features.Projects.Moving.ProjectMovePlanner.Plan(request, await administration.LoadMoveSnapshotAsync(1, _beta.ProjectId));

        plan.CanMove.Should().BeTrue();
        plan.Warnings.Should().Contain(w => w.Contains("No worker in 'Beta' serves gw-alpha") && w.Contains("WorkerGateway.Connect"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("a:b")]
    [InlineData("a b")]
    [InlineData("worker.dead")]
    [InlineData("../x")]
    public async Task Register_RefusesWorkerIdsThatDoNotFitAQueueName(string workerId)
        => (await Gateway.RegisterAsync(_alpha, Registration(workerId), CancellationToken.None)).Should().Be(GatewayRegistration.InvalidWorkerId);

    [Fact]
    public async Task WorkerId_BelongsToOneProject_UntilItsKeysAreRevoked()
    {
        await Gateway.RegisterAsync(_alpha, Registration(), CancellationToken.None);

        (await Gateway.RegisterAsync(_beta, Registration("GW-WORKER"), CancellationToken.None)).Should().Be(GatewayRegistration.TakenByAnotherProject);
        (await Gateway.IsRegisteredAsync(_beta, _workerId, CancellationToken.None)).Should().BeFalse();

        await GetDbContext().Set<MilvaionApiKey>().Where(k => k.Id == _alpha.ApiKeyId).ExecuteUpdateAsync(s => s.SetProperty(k => k.RevokedAt, DateTime.UtcNow));

        (await Gateway.RegisterAsync(_beta, Registration(), CancellationToken.None)).Should().Be(GatewayRegistration.Registered);
    }

    [Fact]
    public async Task Jobs_AreHandedOutInTheirOwnProjectOnly()
    {
        // Both queues exist, for the same worker id.
        await Gateway.RegisterAsync(_alpha, Registration(), CancellationToken.None);
        await Queue.DeclareAsync([PostgresMessageQueue.JobQueue(_beta.ProjectId, _workerId)], CancellationToken.None);

        var occurrence = await SeedOccurrenceAsync(1);

        await EnqueueAsync(_alpha, occurrence);

        (await LeaseAsync(_beta)).Jobs.Should().BeEmpty();

        var job = (await LeaseAsync(_alpha)).Jobs.Single();

        job.OccurrenceId.Should().Be(occurrence.Id);
        job.Redelivered.Should().BeFalse();

        // The lease of another project's job is worthless, even with both ids known.
        (await SettleAsync(_beta, job, GatewaySettlement.Ack)).Should().BeFalse();
        (await Gateway.RenewAsync(_beta, new GatewayRenewRequest { WorkerId = _workerId, Leases = [job] }, CancellationToken.None)).Renewed.Should().Be(0);
        (await Gateway.RenewAsync(_alpha, new GatewayRenewRequest { WorkerId = _workerId, Leases = [job] }, CancellationToken.None)).Renewed.Should().Be(1);
        (await SettleAsync(_alpha, job, GatewaySettlement.Ack)).Should().BeTrue();
        (await SettleAsync(_alpha, job, GatewaySettlement.Ack)).Should().BeFalse();
    }

    [Fact]
    public async Task Lease_WaitsForAJob_AndLeavesExcludedTypes()
    {
        await Gateway.RegisterAsync(_alpha, Registration(), CancellationToken.None);

        var waiting = LeaseAsync(_alpha, waitSeconds: 15);

        await Task.Delay(500);
        waiting.IsCompleted.Should().BeFalse();

        await EnqueueAsync(_alpha, await SeedOccurrenceAsync(1));

        (await waiting.WaitAsync(TimeSpan.FromSeconds(10))).Jobs.Should().ContainSingle();

        await EnqueueAsync(_alpha, await SeedOccurrenceAsync(1), "Busy");

        (await LeaseAsync(_alpha, 0, "Busy")).Jobs.Should().BeEmpty();
        (await LeaseAsync(_alpha)).Jobs.Should().ContainSingle();
    }

    [Fact]
    public async Task Lease_ExpiresWithoutRenewal_AndTheJobIsMarkedRedelivered()
    {
        await Gateway.RegisterAsync(_alpha, Registration(), CancellationToken.None);
        await EnqueueAsync(_alpha, await SeedOccurrenceAsync(1));

        var first = (await LeaseAsync(_alpha)).Jobs.Single();

        // The host's lease is 3 seconds.
        var second = (await LeaseAsync(_alpha, waitSeconds: 10)).Jobs.Single();

        second.Id.Should().Be(first.Id);
        second.Redelivered.Should().BeTrue();
        (await SettleAsync(_alpha, first, GatewaySettlement.Ack)).Should().BeFalse();
    }

    [Fact]
    public async Task LeaseTakenOverByAnotherInstance_FencesTheFirstInstance()
    {
        await Gateway.RegisterAsync(_alpha, Registration(), CancellationToken.None);

        var occurrence = await SeedOccurrenceAsync(1);

        await EnqueueAsync(_alpha, occurrence);

        var first = (await LeaseAsInstanceAsync(_alpha, "gw-worker-1")).Jobs.Single();

        (await ReportAsync(_alpha, occurrence, "gw-worker-1")).Should().Be(1);

        // The first instance is cut off: its lease (3 seconds on this host) expires and another instance takes the job.
        var second = (await LeaseAsInstanceAsync(_alpha, "gw-worker-2", waitSeconds: 10)).Jobs.Single();

        second.Id.Should().Be(first.Id);

        // Back, the first instance learns from its renewal that it lost the lease, and nothing it reports counts any more.
        var renewal = await Gateway.RenewAsync(_alpha, new GatewayRenewRequest { WorkerId = _workerId, Leases = [first] }, CancellationToken.None);

        renewal.Renewed.Should().Be(0);
        renewal.Lost.Should().Equal(first.Id);
        (await Gateway.RenewAsync(_alpha, new GatewayRenewRequest { WorkerId = _workerId, Leases = [second] }, CancellationToken.None)).Lost.Should().BeEmpty();

        (await ReportAsync(_alpha, occurrence, "gw-worker-1", JobOccurrenceStatus.Completed)).Should().Be(0);
        (await ReportAsync(_alpha, occurrence, "gw-worker-2")).Should().Be(1);
        (await SettleAsync(_alpha, first, GatewaySettlement.Ack)).Should().BeFalse();

        (await ReportAsync(_alpha, occurrence, "gw-worker-2", JobOccurrenceStatus.Completed)).Should().Be(1);
        (await SettleAsync(_alpha, second, GatewaySettlement.Ack)).Should().BeTrue();

        // Still refused once the job is gone: a worker may keep its updates through a long outage.
        (await ReportAsync(_alpha, occurrence, "gw-worker-1", JobOccurrenceStatus.Failed)).Should().Be(0);
    }

    [Fact]
    public async Task LeaseTakenOverByTheSameInstance_IsNotFenced()
    {
        await Gateway.RegisterAsync(_alpha, Registration(), CancellationToken.None);

        var occurrence = await SeedOccurrenceAsync(1);

        await EnqueueAsync(_alpha, occurrence);

        var first = (await LeaseAsInstanceAsync(_alpha, "gw-worker-1")).Jobs.Single();
        var again = (await LeaseAsInstanceAsync(_alpha, "gw-worker-1", waitSeconds: 10)).Jobs.Single();

        again.Id.Should().Be(first.Id);

        (await ReportAsync(_alpha, occurrence, "gw-worker-1", JobOccurrenceStatus.Completed)).Should().Be(1);

        // Workers that send no instance id are not fenced either.
        (await ReportAsync(_alpha, occurrence, null, JobOccurrenceStatus.Completed)).Should().Be(1);
        (await SettleAsync(_alpha, again, GatewaySettlement.Ack)).Should().BeTrue();
    }

    [Fact]
    public async Task Retry_IsDeliveredLaterWithItsCount_AndRequeueAtOnce()
    {
        await Gateway.RegisterAsync(_alpha, Registration(), CancellationToken.None);
        await EnqueueAsync(_alpha, await SeedOccurrenceAsync(1));

        (await SettleAsync(_alpha, (await LeaseAsync(_alpha)).Jobs.Single(), GatewaySettlement.Retry, retryCount: 2, delaySeconds: 1)).Should().BeTrue();
        (await LeaseAsync(_alpha)).Jobs.Should().BeEmpty();

        var retried = (await LeaseAsync(_alpha, waitSeconds: 5)).Jobs.Single();

        retried.RetryCount.Should().Be(2);
        retried.Redelivered.Should().BeFalse();

        (await SettleAsync(_alpha, retried, GatewaySettlement.Requeue)).Should().BeTrue();
        (await LeaseAsync(_alpha)).Jobs.Should().ContainSingle();
    }

    [Fact]
    public async Task DeadLetter_BecomesAFailedOccurrence_WithTheUnresolvedJobData()
    {
        const string jobData = "{\"token\":\"{{secret:gw}}\"}";

        await Gateway.RegisterAsync(_alpha, Registration(), CancellationToken.None);

        var occurrence = await SeedOccurrenceAsync(1, JobOccurrenceStatus.Failed, jobData);

        await EnqueueAsync(_alpha, occurrence, jobData: jobData);

        // Leased directly: the gateway would refuse to hand out a job with an unknown secret.
        var message = (await Queue.ClaimAsync(PostgresMessageQueue.JobQueue(1, _workerId), 1, CancellationToken.None)).Single();

        (await SettleAsync(_alpha, new GatewayLease { Id = message.Id, LeaseId = message.LeaseId }, GatewaySettlement.DeadLetter, retryCount: 3, exception: "boom")).Should().BeTrue();

        FailedOccurrence failed = null;
        await WaitUntilAsync(async () => (failed = await GetDbContext().Set<FailedOccurrence>().AsNoTracking().FirstOrDefaultAsync(f => f.OccurrenceId == occurrence.Id)) != null);

        failed.Should().NotBeNull();
        failed.Exception.Should().Contain("boom");
        failed.JobData.Should().Contain("{{secret:gw}}");
    }

    [Fact]
    public async Task JobWithAMissingSecret_IsNotHandedOut_AndFails()
    {
        await Gateway.RegisterAsync(_alpha, Registration(), CancellationToken.None);

        var occurrence = await SeedOccurrenceAsync(1, JobOccurrenceStatus.Queued);

        await EnqueueAsync(_alpha, occurrence, jobData: "{\"token\":\"{{secret:does-not-exist}}\"}");

        (await LeaseAsync(_alpha)).Jobs.Should().BeEmpty();

        JobOccurrence stored = null;
        await WaitUntilAsync(async () => (stored = await GetDbContext().JobOccurrences.AsNoTracking().FirstAsync(o => o.Id == occurrence.Id)).Status == JobOccurrenceStatus.Failed);

        stored.Status.Should().Be(JobOccurrenceStatus.Failed);
        stored.Exception.Should().Contain("does-not-exist");
    }

    [Fact]
    public async Task AiJob_GetsItsConnectionWhenHandedOut_AndTheQueueHoldsNeitherKeyNorSettings()
    {
        await Gateway.RegisterAsync(_alpha, Registration(), CancellationToken.None);

        var key = $"ai-key-{Guid.NewGuid():N}";
        var connectionId = await SeedConnectionAsync("gw-conn", key);
        var occurrence = await SeedOccurrenceAsync(1, JobOccurrenceStatus.Queued, "{\"connection\":\"gw-conn\",\"prompt\":\"hi\"}", AiJobConnection.JobName);
        var job = await GetDbContext().ScheduledJobs.AsNoTracking().FirstAsync(j => j.Id == occurrence.JobId);
        var publisher = _serviceProvider.GetRequiredService<IJobPublisher>();

        (await publisher.PublishJobAsync(job, occurrence.Id)).Should().BeTrue();

        var queued = (await Queue.ClaimAsync(PostgresMessageQueue.JobQueue(1, _workerId), 1, CancellationToken.None)).Single();

        Encoding.UTF8.GetString(queued.Body).Should().NotContain(key).And.NotContain(AiJobConnection.SettingsProperty);

        await Queue.RequeueAsync([queued], TimeSpan.Zero, CancellationToken.None);

        var body = System.Text.Json.JsonDocument.Parse((await LeaseAsync(_alpha)).Jobs.Single().Body).RootElement.GetProperty("jobData").GetString();
        var read = System.Text.Json.JsonSerializer.Deserialize<AiJobConnection>(body, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        read.ResolvedConnection.ApiKey.Should().Be(key);
        read.ResolvedConnection.DefaultModel.Should().Be("test-model");

        // Disabled: refused at dispatch.
        await GetDbContext().AiConnections.Where(c => c.Id == connectionId).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsEnabled, false));

        var act = () => publisher.PublishJobAsync(job, occurrence.Id);

        await act.Should().ThrowAsync<AiConnectionException>();
    }

    [Fact]
    public async Task ConnectorJob_GetsItsRequestWhenHandedOut_AndTheQueueHoldsNeither()
    {
        await Gateway.RegisterAsync(_alpha, Registration(), CancellationToken.None);

        var token = $"token-{Guid.NewGuid():N}";
        var db = GetDbContext();
        var (encrypted, keyId) = _serviceProvider.GetRequiredService<ISecretCipher>().Encrypt(token, ISecretCipher.ContextFor(1, "gw-slack"));

        db.Secrets.Add(new ProjectSecret { Id = Guid.CreateVersion7(), ProjectId = 1, Name = "gw-slack", EncryptedValue = encrypted, KeyId = keyId });
        db.ConnectorConnections.Add(new ConnectorConnection { Id = Guid.CreateVersion7(), ProjectId = 1, Name = "gw-slack", ConnectorKey = "slack", Auth = "token", Secrets = new() { ["token"] = "gw-slack" } });
        await db.SaveChangesAsync();

        var occurrence = await SeedOccurrenceAsync(1, JobOccurrenceStatus.Queued, """{"connector":{"connection":"gw-slack","action":"sendMessage"},"input":{"channel":"c","text":"t"}}""", "HttpRequestSenderJob");
        var job = await GetDbContext().ScheduledJobs.AsNoTracking().FirstAsync(j => j.Id == occurrence.JobId);

        (await _serviceProvider.GetRequiredService<IJobPublisher>().PublishJobAsync(job, occurrence.Id)).Should().BeTrue();

        var queued = (await Queue.ClaimAsync(PostgresMessageQueue.JobQueue(1, _workerId), 1, CancellationToken.None)).Single();

        Encoding.UTF8.GetString(queued.Body).Should().NotContain(token).And.NotContain("slack.com");

        await Queue.RequeueAsync([queued], TimeSpan.Zero, CancellationToken.None);

        var body = System.Text.Json.JsonDocument.Parse((await LeaseAsync(_alpha)).Jobs.Single().Body).RootElement.GetProperty("jobData").GetString();

        body.Should().Contain(token).And.Contain("https://slack.com/api/chat.postMessage");
    }

    private async Task<Guid> SeedConnectionAsync(string name, string key)
    {
        var db = GetDbContext();
        var cipher = _serviceProvider.GetRequiredService<ISecretCipher>();
        var secretName = $"{name}-key";
        var (encrypted, keyId) = cipher.Encrypt(key, ISecretCipher.ContextFor(1, secretName));

        var connection = new AiConnection { Id = Guid.CreateVersion7(), ProjectId = 1, Name = name, Provider = AiConnectionProvider.Anthropic, DefaultModel = "test-model", SecretName = secretName, IsEnabled = true };

        db.AddRange(new ProjectSecret { Id = Guid.CreateVersion7(), ProjectId = 1, Name = secretName, EncryptedValue = encrypted, KeyId = keyId }, connection);
        await db.SaveChangesAsync();

        return connection.Id;
    }

    [Fact]
    public async Task StatusBatch_IsStoredInOneWrite_ForTheWorkersOwnOccurrencesOnly()
    {
        await Gateway.RegisterAsync(_alpha, Registration(), CancellationToken.None);

        var own = new[] { await SeedOccurrenceAsync(1), await SeedOccurrenceAsync(1), await SeedOccurrenceAsync(1) };
        var foreign = await SeedOccurrenceAsync(_beta.ProjectId);

        JobStatusUpdateMessage Status(JobOccurrence occurrence) => new()
        {
            OccurrenceId = occurrence.Id,
            JobId = Guid.CreateVersion7(),
            WorkerId = _workerId,
            InstanceId = $"{_workerId}-1",
            Status = JobOccurrenceStatus.Completed,
            EndTime = DateTime.UtcNow,
            Result = "ok"
        };

        (await Gateway.StatusesAsync(_alpha, _workerId, [.. own.Select(Status), Status(foreign)], CancellationToken.None)).Should().Be(3);

        foreach (var occurrence in own)
            await WaitUntilAsync(async () => (await GetDbContext().JobOccurrences.AsNoTracking().FirstAsync(o => o.Id == occurrence.Id)).Status == JobOccurrenceStatus.Completed);

        (await GetDbContext().JobOccurrences.AsNoTracking().FirstAsync(o => o.Id == foreign.Id)).Status.Should().Be(JobOccurrenceStatus.Running);
    }

    [Fact]
    public async Task StatusAndLogs_AreAcceptedForTheWorkersOwnOccurrencesOnly()
    {
        await Gateway.RegisterAsync(_alpha, Registration(), CancellationToken.None);

        var own = await SeedOccurrenceAsync(1);
        var foreign = await SeedOccurrenceAsync(_beta.ProjectId);

        async Task<int> StatusAsync(JobOccurrence occurrence) => await Gateway.StatusAsync(_alpha, new JobStatusUpdateMessage
        {
            OccurrenceId = occurrence.Id,
            JobId = Guid.CreateVersion7(),
            WorkerId = _workerId,
            InstanceId = $"{_workerId}-1",
            Status = JobOccurrenceStatus.Completed,
            EndTime = DateTime.UtcNow,
            Result = "ok"
        }, CancellationToken.None);

        (await StatusAsync(foreign)).Should().Be(0);
        (await StatusAsync(own)).Should().Be(1);

        WorkerLogMessage Log(JobOccurrence occurrence) => new()
        {
            OccurrenceId = occurrence.Id,
            WorkerId = $"{_workerId}-1",
            Log = new OccurrenceLog { Timestamp = DateTime.UtcNow, Level = "Information", Message = "from the gateway" }
        };

        (await Gateway.LogsAsync(_alpha, _workerId, [Log(own), Log(foreign)], CancellationToken.None)).Should().Be(1);

        await WaitUntilAsync(async () => (await GetDbContext().JobOccurrences.AsNoTracking().FirstAsync(o => o.Id == own.Id)).Status == JobOccurrenceStatus.Completed);
        await WaitUntilAsync(async () => await GetDbContext().JobOccurrenceLogs.AnyAsync(l => l.OccurrenceId == own.Id));

        var db = GetDbContext();

        (await db.JobOccurrences.AsNoTracking().FirstAsync(o => o.Id == own.Id)).Status.Should().Be(JobOccurrenceStatus.Completed);
        (await db.JobOccurrences.AsNoTracking().FirstAsync(o => o.Id == foreign.Id)).Status.Should().Be(JobOccurrenceStatus.Running);
        (await db.JobOccurrenceLogs.AnyAsync(l => l.OccurrenceId == foreign.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task Cancellations_ReturnMissedAndLiveOnes_OfTheOwnProjectOnly()
    {
        await Gateway.RegisterAsync(_alpha, Registration(), CancellationToken.None);

        Task<GatewayCancellationResponse> AskAsync(int waitSeconds, params Guid[] ids)
            => Gateway.CancellationsAsync(_alpha, new GatewayCancellationRequest { WorkerId = _workerId, OccurrenceIds = [.. ids], WaitSeconds = waitSeconds }, CancellationToken.None);

        var missed = await SeedOccurrenceAsync(1, JobOccurrenceStatus.Cancelled);
        var foreign = await SeedOccurrenceAsync(_beta.ProjectId, JobOccurrenceStatus.Cancelled);

        (await AskAsync(0, missed.Id, foreign.Id)).OccurrenceIds.Should().Equal(missed.Id);

        var live = await SeedOccurrenceAsync(1);
        var waiting = AskAsync(15);

        await Task.Delay(1000);
        await GetDbContext().JobOccurrences.Where(o => o.Id == live.Id).ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, JobOccurrenceStatus.Cancelled));

        var cancellation = _serviceProvider.GetRequiredService<IJobCancellationService>();

        await cancellation.PublishCancellationAsync(foreign.Id, foreign.JobId, foreign.Id, "other project");
        await cancellation.PublishCancellationAsync(live.Id, live.JobId, live.Id, "test");

        (await waiting.WaitAsync(TimeSpan.FromSeconds(10))).OccurrenceIds.Should().Equal(live.Id);
    }

    [Fact]
    public async Task Endpoints_RefuseMissingKeys_UsersAndUnregisteredWorkers()
    {
        await SeedRootUserAndSuperAdminRoleAsync();

        var anonymous = _factory.CreateClient();
        (await anonymous.GetAsync($"{_gatewayUrl}/ping")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var admin = await _factory.CreateClient().LoginAsync();
        (await admin.GetAsync($"{_gatewayUrl}/ping")).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "only API keys are accepted");

        // Created by the super admin without permissions: it authenticates, but may not connect workers.
        var created = await (await admin.PostAsJsonAsync($"{GlobalConstant.RoutePrefix}/v1.0/apikeys/apiKey", new CreateApiKeyCommand { Name = "gateway" }))
            .Content.ReadFromJsonAsync<Response<CreatedApiKeyDto>>();
        var keyClient = _factory.CreateClient();

        keyClient.DefaultRequestHeaders.Add(MessageConstant.ApiKey, created.Data.Key);
        (await keyClient.GetAsync($"{_gatewayUrl}/ping")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var db = GetDbContext();
        var permission = await db.Permissions.FirstOrDefaultAsync(p => p.PermissionGroup == "WorkerGateway" && p.Name == "Connect");

        if (permission == null)
        {
            permission = new Permission { Name = "Connect", NormalizedName = "CONNECT", Description = "d", PermissionGroup = "WorkerGateway", PermissionGroupDescription = "d" };
            db.Permissions.Add(permission);
            await db.SaveChangesAsync();
        }

        db.Add(new MilvaionApiKeyPermissionRelation { MilvaionApiKeyId = created.Data.Id, PermissionId = permission.Id });
        await db.SaveChangesAsync();
        await _serviceProvider.GetRequiredService<Application.Interfaces.IApiKeyCacheInvalidator>().InvalidateAsync(created.Data.Id);

        (await keyClient.GetAsync($"{_gatewayUrl}/ping")).StatusCode.Should().Be(HttpStatusCode.OK);

        var lease = new GatewayLeaseRequest { WorkerId = "http-worker" };

        (await keyClient.PostAsJsonAsync($"{_gatewayUrl}/lease", lease)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await keyClient.PostAsJsonAsync($"{_gatewayUrl}/register", Registration("http-worker"))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await keyClient.PostAsJsonAsync($"{_gatewayUrl}/lease", lease)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await keyClient.PostAsJsonAsync($"{_gatewayUrl}/heartbeat", new WorkerHeartbeatMessage { WorkerId = "http-worker", InstanceId = "i", Timestamp = DateTime.UtcNow })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await keyClient.PostAsJsonAsync($"{_gatewayUrl}/settle", new GatewaySettleRequest { WorkerId = "http-worker", Id = 1, LeaseId = Guid.NewGuid() })).StatusCode.Should().Be(HttpStatusCode.Conflict);

        // A batch of status updates is of one worker, and not empty.
        var status = new JobStatusUpdateMessage { OccurrenceId = Guid.CreateVersion7(), WorkerId = "http-worker", Status = JobOccurrenceStatus.Completed };

        (await keyClient.PostAsJsonAsync($"{_gatewayUrl}/status/batch", new[] { status })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await keyClient.PostAsJsonAsync($"{_gatewayUrl}/status/batch", new[] { status, new JobStatusUpdateMessage { OccurrenceId = Guid.CreateVersion7(), WorkerId = "other-worker" } })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await keyClient.PostAsJsonAsync($"{_gatewayUrl}/status/batch", Array.Empty<JobStatusUpdateMessage>())).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // External schedulers do not register as workers: the key admits them, and a batch needs ids.
        (await keyClient.PostAsJsonAsync($"{_gatewayUrl}/external/registrations", new[] { ExternalRegistration("DEFAULT.http") })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await keyClient.PostAsJsonAsync($"{_gatewayUrl}/external/registrations", Array.Empty<ExternalJobRegistrationMessage>())).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await keyClient.PostAsJsonAsync($"{_gatewayUrl}/external/occurrences", new[] { new ExternalJobOccurrenceMessage() })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private static ExternalJobRegistrationMessage ExternalRegistration(string externalJobId) => new()
    {
        ExternalJobId = externalJobId,
        DisplayName = externalJobId,
        JobTypeName = "QuartzJob",
        CronExpression = "0 0 * * * *",
        IsActive = true,
        Source = "Quartz",
        WorkerId = "quartz-worker",
        MessageTimestamp = DateTime.UtcNow
    };

    private async Task<ScheduledJob> WaitForExternalJobAsync(string externalJobId)
    {
        ScheduledJob job = null;

        await WaitUntilAsync(async () => (job = await GetDbContext().ScheduledJobs.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(j => j.ExternalJobId == externalJobId)) != null, 20);

        return job;
    }

    [Fact]
    public async Task ExternalSchedulerEvents_BecomeJobsAndOccurrences_InTheProjectOfTheKey()
    {
        // The scheduler registers its worker through the gateway before it reports jobs, as the SDK does at startup.
        (await Gateway.RegisterAsync(_beta, new WorkerDiscoveryRequest
        {
            WorkerId = "quartz-worker",
            InstanceId = "quartz-worker-1",
            JobTypes = ["DEFAULT.report"],
            RoutingPatterns = new() { ["DEFAULT.report"] = "quartz-worker.default.report.*" },
            MaxParallelJobs = 4,
            Metadata = System.Text.Json.JsonSerializer.Serialize(new WorkerMetadata { IsExternal = true, ExternalScheduler = "Quartz" })
        }, CancellationToken.None)).Should().Be(GatewayRegistration.Registered);

        using (_serviceProvider.GetRequiredService<Application.Interfaces.IProjectContext>().EnterSystemScope())
            await WaitUntilAsync(async () => await _serviceProvider.GetRequiredService<IWorkerStore>().GetWorkerAsync("quartz-worker") != null);

        (await Gateway.ExternalRegistrationsAsync(_beta, [ExternalRegistration("DEFAULT.report")], CancellationToken.None)).Should().Be(1);

        var job = await WaitForExternalJobAsync("DEFAULT.report");

        job.Should().NotBeNull("the tracker consumes the gateway's queue");
        job.ProjectId.Should().Be(_beta.ProjectId);
        job.IsExternal.Should().BeTrue();

        // Another project's key can neither change the job nor report runs of it.
        (await Gateway.ExternalRegistrationsAsync(_alpha, [ExternalRegistration("DEFAULT.report")], CancellationToken.None)).Should().Be(0);
        (await Gateway.ExternalOccurrencesAsync(_alpha, [new ExternalJobOccurrenceMessage { ExternalJobId = "DEFAULT.report", ExternalOccurrenceId = "foreign" }], CancellationToken.None)).Should().Be(0);

        var correlationId = Guid.CreateVersion7();

        (await Gateway.ExternalOccurrencesAsync(_beta, [new ExternalJobOccurrenceMessage
        {
            ExternalJobId = "DEFAULT.report",
            ExternalOccurrenceId = "fire-1",
            CorrelationId = correlationId,
            JobTypeName = "QuartzJob",
            WorkerId = "quartz-worker",
            EventType = ExternalOccurrenceEventType.Starting,
            Status = JobOccurrenceStatus.Running,
            StartTime = DateTime.UtcNow,
            MessageTimestamp = DateTime.UtcNow
        }], CancellationToken.None)).Should().Be(1);

        JobOccurrence occurrence = null;

        await WaitUntilAsync(async () => (occurrence = await GetDbContext().JobOccurrences.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(o => o.JobId == job.Id)) != null, 20);

        occurrence.Should().NotBeNull();
        occurrence.ProjectId.Should().Be(_beta.ProjectId);
    }
}
