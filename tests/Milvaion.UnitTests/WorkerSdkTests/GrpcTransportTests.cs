using FluentAssertions;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Milvasoft.Milvaion.Sdk.Grpc;
using Milvasoft.Milvaion.Sdk.Models;
using Milvasoft.Milvaion.Sdk.Utils.Kafka;
using Milvasoft.Milvaion.Sdk.Worker;
using Milvasoft.Milvaion.Sdk.Worker.Grpc;
using Milvasoft.Milvaion.Sdk.Worker.Http;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using System.Net;
using System.Text.Json;

namespace Milvaion.UnitTests.WorkerSdkTests;

[Trait("SDK Unit Tests", "gRPC transport unit tests.")]
public class GrpcTransportTests
{
    #region Message mapping

    [Fact]
    public void Job_ShouldSurviveTheFrame()
    {
        var job = new GatewayJob
        {
            Id = 42,
            LeaseId = Guid.NewGuid(),
            OccurrenceId = Guid.NewGuid(),
            RetryCount = 3,
            Redelivered = true,
            Body = """{"id":"x","jobNameInWorker":"A"}"""
        };

        var frame = JobDispatch.Parser.ParseFrom(job.ToFrame().ToByteArray());

        frame.ToModel().Should().BeEquivalentTo(job);
    }

    [Fact]
    public void Job_WithoutBody_ShouldMapToAnEmptyBody()
        => new GatewayJob { Id = 1, LeaseId = Guid.NewGuid(), OccurrenceId = Guid.NewGuid() }.ToFrame().Body.Should().BeEmpty();

    [Theory]
    [InlineData(GatewaySettlement.Ack)]
    [InlineData(GatewaySettlement.Requeue)]
    [InlineData(GatewaySettlement.Retry)]
    [InlineData(GatewaySettlement.DeadLetter)]
    public void Settlement_ShouldSurviveTheFrame_WithTheStreamsWorker(GatewaySettlement settlement)
    {
        var request = new GatewaySettleRequest
        {
            WorkerId = "ignored-on-the-wire",
            Id = 7,
            LeaseId = Guid.NewGuid(),
            Settlement = settlement,
            RetryCount = 2,
            MaxRetries = 5,
            DelaySeconds = 30,
            Exception = "boom",
            Status = JobOccurrenceStatus.TimedOut
        };

        var model = Settle.Parser.ParseFrom(request.ToFrame().ToByteArray()).ToModel("stream-worker");

        model.Should().BeEquivalentTo(request, o => o.Excluding(r => r.WorkerId));
        model.WorkerId.Should().Be("stream-worker", "the worker id is the stream's, never the frame's");
    }

    [Fact]
    public void Settlement_ShouldDefaultToFailed_AndNullException()
    {
        var model = new Settle { Id = 1, LeaseId = Guid.NewGuid().ToString(), Settlement = Settlement.DeadLetter }.ToModel("w");

        model.Status.Should().Be(JobOccurrenceStatus.Failed);
        model.Exception.Should().BeNull();
    }

    [Fact]
    public void UnknownSettlement_ShouldNotMapToAKnownOne()
        => Enum.IsDefined(new Settle { Settlement = (Settlement)99 }.ToModel("w").Settlement).Should().BeFalse();

    [Fact]
    public void Renewal_ShouldSurviveTheFrames()
    {
        var leases = new List<GatewayLease> { new() { Id = 1, LeaseId = Guid.NewGuid() }, new() { Id = 2, LeaseId = Guid.NewGuid() } };

        var request = Renew.Parser.ParseFrom(leases.ToFrame().ToByteArray()).ToModel("w");

        request.WorkerId.Should().Be("w");
        request.Leases.Should().BeEquivalentTo(leases);

        var answer = RenewResult.Parser.ParseFrom(new GatewayRenewResponse { Renewed = 1, Lost = [2] }.ToFrame(9).ToByteArray());

        answer.Seq.Should().Be(9);
        answer.ToModel().Should().BeEquivalentTo(new GatewayRenewResponse { Renewed = 1, Lost = [2] });
    }

    [Fact]
    public void Cancellation_ShouldCarryTheOccurrences_AndDropIdsThatAreNotGuids()
    {
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var frame = ids.ToCancelFrame();

        frame.OccurrenceIds.Add("not-a-guid");
        frame.OccurrenceIds.Add(Guid.Empty.ToString());

        frame.OccurrenceIds.ToOccurrenceIds().Should().Equal(ids);
    }

    [Fact]
    public void Json_ShouldBeReadLikeTheHttpGatewayReadsIt()
    {
        // The SDK's publishers serialize with the default (PascalCase) settings.
        var occurrenceId = Guid.NewGuid();
        var json = ByteString.CopyFrom(JsonSerializer.SerializeToUtf8Bytes(new JobStatusUpdateMessage { OccurrenceId = occurrenceId, WorkerId = "w", Status = JobOccurrenceStatus.Completed }));

        var message = GatewayGrpcMapping.FromJson<JobStatusUpdateMessage>(json);

        message.OccurrenceId.Should().Be(occurrenceId);
        message.WorkerId.Should().Be("w");
        message.Status.Should().Be(JobOccurrenceStatus.Completed);

        GatewayGrpcMapping.FromJson<JobStatusUpdateMessage>(ByteString.Empty).Should().BeNull();
        GatewayGrpcMapping.FromJson<WorkerDiscoveryRequest>(GatewayGrpcMapping.ToJson(new WorkerDiscoveryRequest { WorkerId = "a", InstanceId = "a-1" })).InstanceId.Should().Be("a-1");

        var invalid = () => GatewayGrpcMapping.FromJson<JobStatusUpdateMessage>(ByteString.CopyFromUtf8("{not json"));

        invalid.Should().Throw<JsonException>();
    }

    #endregion

    #region Flow control

    [Fact]
    public void Credits_ShouldBeTakenNoMoreThanGranted()
    {
        var window = new CreditWindow();

        window.TryTake(5).Should().Be(0);

        window.Grant(3).Should().Be(3);
        window.TryTake(5).Should().Be(3);
        window.TryTake(1).Should().Be(0);

        window.Return(2);
        window.Available.Should().Be(2);
    }

    [Fact]
    public void Credits_ShouldIgnoreNegativeGrants_AndBeCappedAtTheLimit()
    {
        var window = new CreditWindow(limit: 10);

        window.Grant(-5);
        window.Grant(0);
        window.Available.Should().Be(0);

        window.Grant(8);
        window.Grant(8);
        window.Available.Should().Be(10);

        window.Grant(int.MaxValue);
        window.Available.Should().Be(10, "a grant cannot overflow");

        window.Reset(3);
        window.Available.Should().Be(3);

        window.Reset(-1);
        window.Available.Should().Be(0);
    }

    [Fact]
    public async Task Credits_WaitShouldCompleteOnlyWhenACreditIsGranted()
    {
        var window = new CreditWindow();
        var waiting = window.WaitAsync(CancellationToken.None);

        await Task.Delay(50);
        waiting.IsCompleted.Should().BeFalse();

        window.Grant(1);

        await waiting.WaitAsync(TimeSpan.FromSeconds(5));

        window.WaitAsync(CancellationToken.None).IsCompleted.Should().BeTrue("a credit is available");
    }

    [Fact]
    public async Task Credits_WaitShouldKeepWaiting_WhenAnotherTakerWasFaster()
    {
        var window = new CreditWindow();
        var waiting = window.WaitAsync(CancellationToken.None);

        // Granted and taken at once: nothing is left, so the waiter must not wake up for nothing.
        window.Grant(1);
        window.TryTake(1);

        await Task.Delay(50);

        window.Grant(1);
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Credits_WaitShouldBeCancellable()
    {
        using var cancellation = new CancellationTokenSource(50);

        var wait = () => new CreditWindow().WaitAsync(cancellation.Token);

        await wait.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task Credits_ShouldNotBeTakenTwice_UnderConcurrency()
    {
        var window = new CreditWindow();
        var taken = 0;

        window.Grant(1000);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            while (window.TryTake(3) is var n && n > 0)
                Interlocked.Add(ref taken, n);
        })));

        taken.Should().Be(1000);
        window.Available.Should().Be(0);
    }

    #endregion

    #region Reconnect policy

    [Fact]
    public void Backoff_ShouldDoubleUpToTheMaximum()
    {
        var backoff = new ReconnectBackoff(TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(4), () => 1);

        var delays = Enumerable.Range(0, 7).Select(_ => backoff.Next().TotalMilliseconds).ToList();

        delays.Should().Equal(500, 1000, 2000, 4000, 4000, 4000, 4000);
        backoff.Attempt.Should().Be(7);
    }

    [Fact]
    public void Backoff_ShouldJitter_ButNeverDropBelowATenthOfTheCeiling()
    {
        var backoff = new ReconnectBackoff(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30), () => 0);

        backoff.Next().Should().Be(TimeSpan.FromMilliseconds(100), "a reconnect loop must not spin");

        var half = new ReconnectBackoff(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30), () => 0.5);

        half.Next().Should().Be(TimeSpan.FromMilliseconds(500));
        half.Next().Should().Be(TimeSpan.FromMilliseconds(1000));
    }

    [Fact]
    public void Backoff_ShouldStartOverAfterASuccess()
    {
        var backoff = new ReconnectBackoff(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30), () => 1);

        backoff.Next();
        backoff.Next();
        backoff.Next();
        backoff.NextCeiling.Should().Be(TimeSpan.FromSeconds(8));

        backoff.Reset();

        backoff.Attempt.Should().Be(0);
        backoff.Next().Should().Be(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void Backoff_ShouldNotOverflow_AfterManyAttempts()
    {
        var backoff = new ReconnectBackoff(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30), () => 1);

        for (var i = 0; i < 200; i++)
            backoff.Next().Should().BeLessThanOrEqualTo(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void Backoff_ShouldFixAnInvalidConfiguration()
    {
        var backoff = new ReconnectBackoff(TimeSpan.Zero, TimeSpan.Zero, () => 1);

        backoff.Next().Should().Be(TimeSpan.FromMilliseconds(100));
    }

    #endregion

    #region Errors and fallback

    [Theory]
    [InlineData("PERMISSION_DENIED", HttpStatusCode.Forbidden)]
    [InlineData("UNAUTHENTICATED", HttpStatusCode.Unauthorized)]
    [InlineData("INVALID_ARGUMENT", HttpStatusCode.BadRequest)]
    [InlineData("FAILED_PRECONDITION", HttpStatusCode.Conflict)]
    [InlineData("UNAVAILABLE", HttpStatusCode.ServiceUnavailable)]
    [InlineData("SOMETHING_NEW", HttpStatusCode.ServiceUnavailable)]
    public void RefusedFrame_ShouldLookLikeTheHttpGatewaysAnswer(string code, HttpStatusCode expected)
        => GrpcGatewayConnection.ToGatewayException(new Ack { Ok = false, ErrorCode = code, ErrorMessage = "m" }).StatusCode.Should().Be(expected);

    [Theory]
    [InlineData(StatusCode.Unauthenticated, HttpStatusCode.Unauthorized)]
    [InlineData(StatusCode.PermissionDenied, HttpStatusCode.Forbidden)]
    [InlineData(StatusCode.Unavailable, HttpStatusCode.ServiceUnavailable)]
    [InlineData(StatusCode.Unimplemented, HttpStatusCode.NotFound)]
    public void FailedCall_ShouldLookLikeTheHttpGatewaysAnswer(StatusCode code, HttpStatusCode expected)
        => GrpcGatewayConnection.ToGatewayException(new RpcException(new Status(code, "d"))).StatusCode.Should().Be(expected);

    [Fact]
    public void EndpointsThatDoNotSpeakGrpc_ShouldBeToldApartFromUnreachableOnes()
    {
        GrpcGatewayConnection.IsNotGrpc(new RpcException(new Status(StatusCode.Unimplemented, "Service is unimplemented."))).Should().BeTrue();
        GrpcGatewayConnection.IsNotGrpc(new RpcException(new Status(StatusCode.Internal, "Bad gRPC response. Invalid content-type value: text/html"))).Should().BeTrue();
        GrpcGatewayConnection.IsNotGrpc(new RpcException(new Status(StatusCode.Internal, "Error starting gRPC call.", new HttpRequestException("HTTP/1.1 required")))).Should().BeTrue();

        GrpcGatewayConnection.IsNotGrpc(new RpcException(new Status(StatusCode.Unavailable, "No connection could be made"))).Should().BeFalse("the HTTP gateway would not be reachable either");
        GrpcGatewayConnection.IsNotGrpc(new RpcException(new Status(StatusCode.PermissionDenied, "no"))).Should().BeFalse();
        GrpcGatewayConnection.IsNotGrpc(new TimeoutException()).Should().BeFalse();
    }

    #endregion

    #region Settings and registration

    private static WorkerOptions Options(string endpoint = "https://milvaion.test", bool allowInsecure = false) => new()
    {
        WorkerId = "grpc-worker",
        MaxParallelJobs = 2,
        Transport = new WorkerTransportSettings { Type = MessageTransportType.Grpc },
        Grpc = new GrpcTransportSettings { Endpoint = endpoint, ApiKey = "key", AllowInsecure = allowInsecure }
    };

    [Theory]
    [InlineData(null, "key", false)]
    [InlineData("ftp://host", "key", false)]
    [InlineData("https://host", "", false)]
    [InlineData("http://host", "key", false)]
    public void Settings_ShouldBeValidated(string endpoint, string apiKey, bool allowInsecure)
    {
        var options = Options();

        options.Grpc = new GrpcTransportSettings { Endpoint = endpoint, ApiKey = apiKey, AllowInsecure = allowInsecure };

        var action = () => new GrpcGatewayConnection(options, null);

        action.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Settings_ShouldAllowCleartext_OnlyWhenAskedTo()
    {
        using var connection = new GrpcGatewayConnection(Options("http://localhost:5001", allowInsecure: true), null);

        connection.Address.Should().Be("http://localhost:5001");
        connection.IsConnected.Should().BeFalse("the stream opens with the first registration");
    }

    [Fact]
    public void Connection_ShouldBeSharedByTheInstance_AndClosedByItsLastUser()
    {
        var options = Options();

        options.RegenerateInstanceId();

        var first = GrpcGatewayConnection.Acquire(options, null);
        var second = GrpcGatewayConnection.Acquire(options, null);

        second.Should().BeSameAs(first);

        second.Dispose();
        first.Dispose();

        using var third = GrpcGatewayConnection.Acquire(options, null);

        third.Should().NotBeSameAs(first, "the last user closed the first one");
    }

    [Fact]
    public void GrpcWorker_ShouldRegisterTheConnection_AndNoRedis()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
        {
            ["Worker:WorkerId"] = "grpc-worker",
            ["Worker:Transport:Type"] = "Grpc",
            ["Worker:Grpc:Endpoint"] = "https://milvaion.test",
            ["Worker:Grpc:ApiKey"] = "key",
            ["Worker:Redis:ConnectionString"] = "redis:6379"
        }).Build();

        var services = new ServiceCollection();

        services.AddLogging();
        services.AddMilvaionWorkerCore(configuration, requireJobConsumers: true);

        using var provider = services.BuildServiceProvider();

        provider.GetService<StackExchange.Redis.IConnectionMultiplexer>().Should().BeNull();
        provider.GetService<GrpcGatewayConnection>().Should().NotBeNull();
        provider.GetService<WorkerGatewayClient>().Should().BeNull();

        var options = provider.GetRequiredService<IOptions<WorkerOptions>>().Value;

        options.UsesGrpc.Should().BeTrue();
        options.UsesGateway.Should().BeTrue();
        options.UsesHttp.Should().BeFalse();

        // External schedulers send their events through the gateway too.
        var externalScheduler = () => new ServiceCollection().AddLogging().AddMilvaionWorkerCore(configuration, requireJobConsumers: false);

        externalScheduler.Should().NotThrow();
    }

    [Fact]
    public void GrpcWorker_ShouldRefuseAnInsecureEndpoint_AtRegistration()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
        {
            ["Worker:Transport:Type"] = "Grpc",
            ["Worker:Grpc:Endpoint"] = "http://milvaion.test",
            ["Worker:Grpc:ApiKey"] = "key"
        }).Build();

        var action = () => new ServiceCollection().AddLogging().AddMilvaionWorkerCore(configuration, requireJobConsumers: true);

        action.Should().Throw<InvalidOperationException>().WithMessage("*AllowInsecure*");
    }

    #endregion
}
