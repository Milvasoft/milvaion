using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Interfaces.RabbitMQ;
using Milvaion.Domain;
using Milvaion.Infrastructure.Services.Postgres;
using Milvaion.Infrastructure.Services.RabbitMQ.Gateway;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Models;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.Services;

/// <summary>
/// The worker gateway bridged to RabbitMQ, on the host the services collection already runs (RabbitMQ, Redis, PostgreSQL):
/// a gateway worker registers, the API dispatches a job to it the way it dispatches to a direct worker, and the gateway
/// consumes it on the worker's behalf, hands it out and acknowledges it on settlement.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class RabbitMQWorkerGatewayTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private RabbitMQWorkerGatewayService Gateway => _serviceProvider.GetRequiredService<RabbitMQWorkerGatewayService>();

    private async Task<GatewayCaller> SeedKeyAsync()
    {
        var db = GetDbContext();
        var key = new MilvaionApiKey { ProjectId = 1, Name = "rabbit-gateway", MaskedKey = "mk_****", KeyVersion = 1 };

        db.Add(key);
        await db.SaveChangesAsync();

        return new GatewayCaller(key.Id, 1);
    }

    private async Task<(ScheduledJob Job, JobOccurrence Occurrence)> SeedAsync(string workerId)
    {
        var db = GetDbContext();
        var job = new ScheduledJob
        {
            Id = Guid.CreateVersion7(),
            ProjectId = 1,
            DisplayName = "Gateway job",
            JobNameInWorker = "SendJob",
            WorkerId = workerId,
            JobData = "{}",
            ExecuteAt = DateTime.UtcNow,
            IsActive = true,
            CreationDate = DateTime.UtcNow
        };

        var occurrence = new JobOccurrence
        {
            Id = Guid.CreateVersion7(),
            ProjectId = 1,
            JobId = job.Id,
            JobName = job.JobNameInWorker,
            WorkerId = workerId,
            Status = JobOccurrenceStatus.Queued,
            CreatedAt = DateTime.UtcNow,
            CreationDate = DateTime.UtcNow
        };

        occurrence.CorrelationId = occurrence.Id;

        db.AddRange(job, occurrence);
        await db.SaveChangesAsync();

        return (job, occurrence);
    }

    [Fact]
    public async Task GatewayWorker_ReceivesTheJobTheApiDispatches_AndSettlesIt()
    {
        var caller = await SeedKeyAsync();
        var workerId = $"rgw-{Guid.CreateVersion7():N}"[..20];
        var instanceId = $"{workerId}-1";

        (await Gateway.RegisterAsync(caller, new WorkerDiscoveryRequest { WorkerId = workerId, InstanceId = instanceId, JobTypes = ["SendJob"], MaxParallelJobs = 2 }, CancellationToken.None))
            .Should().Be(GatewayRegistration.Registered);

        var (job, occurrence) = await SeedAsync(workerId);

        // The dispatcher's publisher: routing key {worker}.send.job, bound to the queue the gateway declared for the worker.
        (await _serviceProvider.GetRequiredService<IRabbitMQPublisher>().PublishJobAsync(job, occurrence.Id)).Should().BeTrue("the gateway declared and bound the worker's queue");

        var lease = await Gateway.LeaseAsync(caller, new GatewayLeaseRequest { WorkerId = workerId, InstanceId = instanceId, MaxJobs = 1, WaitSeconds = 15 }, CancellationToken.None);

        var handed = lease.Jobs.Should().ContainSingle().Subject;

        handed.OccurrenceId.Should().Be(occurrence.Id);
        handed.Body.Should().Contain("SendJob");

        (await Gateway.RenewAsync(caller, new GatewayRenewRequest { WorkerId = workerId, Leases = [new GatewayLease { Id = handed.Id, LeaseId = handed.LeaseId }] }, CancellationToken.None))
            .Renewed.Should().Be(1);

        (await Gateway.SettleAsync(caller, new GatewaySettleRequest { WorkerId = workerId, Id = handed.Id, LeaseId = handed.LeaseId, Settlement = GatewaySettlement.Ack }, CancellationToken.None))
            .Should().BeTrue();

        (await Gateway.SettleAsync(caller, new GatewaySettleRequest { WorkerId = workerId, Id = handed.Id, LeaseId = handed.LeaseId, Settlement = GatewaySettlement.Ack }, CancellationToken.None))
            .Should().BeFalse("it is acknowledged");

        // Acknowledged: nothing is delivered again.
        (await Gateway.LeaseAsync(caller, new GatewayLeaseRequest { WorkerId = workerId, InstanceId = instanceId, MaxJobs = 1, WaitSeconds = 2 }, CancellationToken.None))
            .Jobs.Should().BeEmpty();
    }

    [Fact]
    public async Task RequeuedJob_IsDeliveredAgain_ToTheNextRequest()
    {
        var caller = await SeedKeyAsync();
        var workerId = $"rgw-{Guid.CreateVersion7():N}"[..20];
        var instanceId = $"{workerId}-1";

        await Gateway.RegisterAsync(caller, new WorkerDiscoveryRequest { WorkerId = workerId, InstanceId = instanceId, JobTypes = ["SendJob"], MaxParallelJobs = 2 }, CancellationToken.None);

        var (job, occurrence) = await SeedAsync(workerId);

        await _serviceProvider.GetRequiredService<IRabbitMQPublisher>().PublishJobAsync(job, occurrence.Id);

        var request = new GatewayLeaseRequest { WorkerId = workerId, InstanceId = instanceId, MaxJobs = 1, WaitSeconds = 15 };
        var first = (await Gateway.LeaseAsync(caller, request, CancellationToken.None)).Jobs.Single();

        (await Gateway.SettleAsync(caller, new GatewaySettleRequest { WorkerId = workerId, Id = first.Id, LeaseId = first.LeaseId, Settlement = GatewaySettlement.Requeue }, CancellationToken.None))
            .Should().BeTrue();

        var again = (await Gateway.LeaseAsync(caller, request, CancellationToken.None)).Jobs.Single();

        again.OccurrenceId.Should().Be(occurrence.Id);
        again.Redelivered.Should().BeTrue();

        await Gateway.SettleAsync(caller, new GatewaySettleRequest { WorkerId = workerId, Id = again.Id, LeaseId = again.LeaseId, Settlement = GatewaySettlement.Ack }, CancellationToken.None);
    }
}
