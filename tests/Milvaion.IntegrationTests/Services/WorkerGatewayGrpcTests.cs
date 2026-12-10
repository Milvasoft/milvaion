using FluentAssertions;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Dtos.ApiKeyDtos;
using Milvaion.Application.Features.ApiKeys.CreateApiKey;
using Milvaion.Application.Utils.Constants;
using Milvaion.Domain;
using Milvaion.Infrastructure.Services.Postgres;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Milvasoft.Milvaion.Sdk.Grpc;
using Milvasoft.Milvaion.Sdk.Models;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.Services;

/// <summary>
/// The gRPC worker gateway (WorkerGateway:Grpc:Enabled) on a host that uses nothing but PostgreSQL: one stream registers
/// the worker, receives a job from the queue against its credit, settles it and reports its status.
/// </summary>
[Collection(nameof(PostgresTestCollection))]
public class WorkerGatewayGrpcTests(PostgresWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _workerId = "grpc-gw-worker";

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();

        // The database reset between tests also empties the queue list the host declared at startup.
        await _serviceProvider.GetRequiredService<PostgresTransportMaintenanceService>().DeclareQueuesAsync(CancellationToken.None);
    }

    private async Task<(string Key, int ProjectId)> CreateKeyAsync(bool withPermission)
    {
        await SeedRootUserAndSuperAdminRoleAsync();

        var admin = await _factory.CreateClient().LoginAsync();
        var created = await (await admin.PostAsJsonAsync($"{GlobalConstant.RoutePrefix}/v1.0/apikeys/apiKey", new CreateApiKeyCommand { Name = "grpc-gateway" }))
            .Content.ReadFromJsonAsync<Response<CreatedApiKeyDto>>();

        var db = GetDbContext();

        if (withPermission)
        {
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
        }

        var projectId = await db.Set<MilvaionApiKey>().Where(k => k.Id == created.Data.Id).Select(k => k.ProjectId ?? 1).SingleAsync();

        return (created.Data.Key, projectId);
    }

    private WorkerGateway.WorkerGatewayClient Client()
    {
        var channel = GrpcChannel.ForAddress(_factory.Server.BaseAddress, new GrpcChannelOptions { HttpHandler = _factory.Server.CreateHandler() });

        return new WorkerGateway.WorkerGatewayClient(channel);
    }

    private static Metadata Headers(string key) => new() { { MessageConstant.ApiKey, key } };

    private static ByteString Json<T>(T value) => ByteString.CopyFrom(JsonSerializer.SerializeToUtf8Bytes(value));

    private async Task<JobOccurrence> SeedAndEnqueueAsync(int projectId)
    {
        var db = GetDbContext();
        var job = new ScheduledJob
        {
            Id = Guid.CreateVersion7(),
            ProjectId = projectId,
            DisplayName = "gRPC gateway job",
            JobNameInWorker = "GrpcJob",
            WorkerId = _workerId,
            JobData = "{}",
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
            Status = JobOccurrenceStatus.Queued,
            CreatedAt = DateTime.UtcNow,
            CreationDate = DateTime.UtcNow
        };

        occurrence.CorrelationId = occurrence.Id;

        db.AddRange(job, occurrence);
        await db.SaveChangesAsync();

        var queue = _serviceProvider.GetRequiredService<PostgresMessageQueue>();

        await queue.PublishAsync(PostgresMessageQueue.JobQueue(projectId, _workerId),
                                 Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { id = job.Id, displayName = job.DisplayName, jobNameInWorker = "GrpcJob", jobData = "{}" })),
                                 new Dictionary<string, string> { ["JobType"] = "GrpcJob" }, job.Id.ToString(), occurrence.Id.ToString(), 0, CancellationToken.None);

        return occurrence;
    }

    [Fact]
    public async Task Ping_RefusesKeysWithoutTheGatewayPermission()
    {
        var (key, _) = await CreateKeyAsync(withPermission: false);

        var anonymous = async () => await Client().PingAsync(new PingRequest());
        var refused = async () => await Client().PingAsync(new PingRequest(), Headers(key));

        (await anonymous.Should().ThrowAsync<RpcException>()).Which.StatusCode.Should().Be(StatusCode.Unauthenticated);
        (await refused.Should().ThrowAsync<RpcException>()).Which.StatusCode.Should().Be(StatusCode.PermissionDenied);
    }

    [Fact]
    public async Task Stream_RegistersTheWorker_PushesAJobAgainstACredit_AndTakesItsSettlement()
    {
        var (key, projectId) = await CreateKeyAsync(withPermission: true);

        (await Client().PingAsync(new PingRequest(), Headers(key))).LeaseSeconds.Should().BePositive();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var call = Client().Connect(Headers(key), cancellationToken: timeout.Token);

        // No credit yet: the gateway must not hand out the job.
        var registration = new WorkerDiscoveryRequest { WorkerId = _workerId, InstanceId = $"{_workerId}-1", JobTypes = ["GrpcJob"], MaxParallelJobs = 2 };

        await call.RequestStream.WriteAsync(new WorkerFrame { Hello = new Hello { RegistrationJson = Json(registration), Credits = 0 } });

        (await call.ResponseStream.MoveNext(timeout.Token)).Should().BeTrue();
        call.ResponseStream.Current.KindCase.Should().Be(GatewayFrame.KindOneofCase.Welcome);

        var occurrence = await SeedAndEnqueueAsync(projectId);

        await call.RequestStream.WriteAsync(new WorkerFrame { Credits = new Credits { Grant = 1 } });

        (await call.ResponseStream.MoveNext(timeout.Token)).Should().BeTrue();

        var dispatched = call.ResponseStream.Current;

        dispatched.KindCase.Should().Be(GatewayFrame.KindOneofCase.Job);
        dispatched.Job.OccurrenceId.Should().Be(occurrence.Id.ToString());

        // The job is reported running and settled on the same stream.
        await call.RequestStream.WriteAsync(new WorkerFrame
        {
            Seq = 1,
            Statuses = new StatusBatch
            {
                Json = { Json(new JobStatusUpdateMessage { OccurrenceId = occurrence.Id, JobId = occurrence.JobId, WorkerId = _workerId, InstanceId = registration.InstanceId, Status = JobOccurrenceStatus.Running, MessageTimestamp = DateTime.UtcNow }) }
            }
        });

        await call.RequestStream.WriteAsync(new WorkerFrame
        {
            Seq = 2,
            Settle = new Settle { Id = dispatched.Job.Id, LeaseId = dispatched.Job.LeaseId, Settlement = Settlement.Ack, Status = (int)JobOccurrenceStatus.Completed }
        });

        var answers = new Dictionary<ulong, Ack>();

        while (answers.Count < 2 && await call.ResponseStream.MoveNext(timeout.Token))
        {
            if (call.ResponseStream.Current.KindCase == GatewayFrame.KindOneofCase.Ack)
                answers[call.ResponseStream.Current.Ack.Seq] = call.ResponseStream.Current.Ack;
        }

        answers[1].Ok.Should().BeTrue(answers[1].ErrorMessage);
        answers[1].Accepted.Should().Be(1);
        answers[2].Ok.Should().BeTrue(answers[2].ErrorMessage);

        // Settling the same lease again is refused: it is not held any more.
        await call.RequestStream.WriteAsync(new WorkerFrame
        {
            Seq = 3,
            Settle = new Settle { Id = dispatched.Job.Id, LeaseId = dispatched.Job.LeaseId, Settlement = Settlement.Ack }
        });

        while (await call.ResponseStream.MoveNext(timeout.Token) && call.ResponseStream.Current.KindCase != GatewayFrame.KindOneofCase.Ack)
        {
        }

        call.ResponseStream.Current.Ack.Ok.Should().BeFalse();
        call.ResponseStream.Current.Ack.ErrorCode.Should().Be("FAILED_PRECONDITION");

        await call.RequestStream.CompleteAsync();
    }
}
