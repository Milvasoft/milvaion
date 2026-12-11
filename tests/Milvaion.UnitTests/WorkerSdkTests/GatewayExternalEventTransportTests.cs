using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Infrastructure.Services.Postgres;
using Milvasoft.Milvaion.Sdk.Utils;
using Milvasoft.Milvaion.Sdk.Utils.Kafka;
using Milvasoft.Milvaion.Sdk.Worker;
using Milvasoft.Milvaion.Sdk.Worker.ExternalScheduler;
using Milvasoft.Milvaion.Sdk.Worker.Http;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Milvaion.UnitTests.WorkerSdkTests;

[Trait("SDK Unit Tests", "External scheduler events over the worker gateway.")]
public class GatewayExternalEventTransportTests
{
    private sealed class FakeGateway : HttpMessageHandler
    {
        public ConcurrentQueue<(string Path, string ApiKey, string Body)> Requests { get; } = new();

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);

            Requests.Enqueue((request.RequestUri.AbsolutePath, request.Headers.GetValues("X-ApiKey").Single(), body));

            return new HttpResponseMessage(Status) { Content = new StringContent(Status == HttpStatusCode.OK ? """{"accepted":1}""" : """{"message":"no"}""") };
        }
    }

    private static WorkerOptions HttpWorker() => new()
    {
        WorkerId = "quartz-worker",
        Transport = new WorkerTransportSettings { Type = MessageTransportType.Http },
        Http = new HttpTransportSettings { BaseUrl = "http://milvaion.test/", ApiKey = "key-1" }
    };

    [Fact]
    public async Task PublishAsync_ShouldPostTheEventAsAListToTheQueuePath()
    {
        var gateway = new FakeGateway();
        await using var transport = new GatewayExternalEventTransport(HttpWorker(), null, gateway);

        await transport.PublishAsync(WorkerConstant.Queues.ExternalJobRegistration, Encoding.UTF8.GetBytes("""{"ExternalJobId":"DEFAULT.a"}"""), CancellationToken.None);
        await transport.PublishAsync(WorkerConstant.Queues.ExternalJobOccurrence, Encoding.UTF8.GetBytes("""{"ExternalJobId":"DEFAULT.a"}"""), CancellationToken.None);

        var requests = gateway.Requests.ToList();

        requests.Select(r => r.Path).Should().Equal("/api/v1/worker-gateway/external/registrations", "/api/v1/worker-gateway/external/occurrences");
        requests.Should().OnlyContain(r => r.ApiKey == "key-1");

        using var body = JsonDocument.Parse(requests[0].Body);

        body.RootElement.ValueKind.Should().Be(JsonValueKind.Array);
        body.RootElement[0].GetProperty("ExternalJobId").GetString().Should().Be("DEFAULT.a");
    }

    [Fact]
    public async Task PublishAsync_ShouldDropAnEventTheGatewayRefuses()
    {
        var gateway = new FakeGateway { Status = HttpStatusCode.BadRequest };
        await using var transport = new GatewayExternalEventTransport(HttpWorker(), null, gateway);

        var act = () => transport.PublishAsync(WorkerConstant.Queues.ExternalJobOccurrence, Encoding.UTF8.GetBytes("{}"), CancellationToken.None);

        // Retrying it would hold up every event behind it.
        await act.Should().NotThrowAsync();
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task PublishAsync_ShouldThrow_WhenTheGatewayMayTakeTheEventLater(HttpStatusCode status)
    {
        var gateway = new FakeGateway { Status = status };
        await using var transport = new GatewayExternalEventTransport(HttpWorker(), null, gateway);

        var act = () => transport.PublishAsync(WorkerConstant.Queues.ExternalJobOccurrence, Encoding.UTF8.GetBytes("{}"), CancellationToken.None);

        await act.Should().ThrowAsync<WorkerGatewayException>();
    }

    [Fact]
    public async Task PublishAsync_ShouldRefuseAQueueThatIsNotAnExternalSchedulerQueue()
    {
        await using var transport = new GatewayExternalEventTransport(HttpWorker(), null, new FakeGateway());

        var act = () => transport.PublishAsync(WorkerConstant.Queues.StatusUpdates, Encoding.UTF8.GetBytes("{}"), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Theory]
    [InlineData(null, "https://grpc.milvaion.test")]
    [InlineData("https://http.milvaion.test", "https://http.milvaion.test")]
    public void HttpOptions_ShouldUseTheHttpAddressOfAGrpcWorker(string fallbackBaseUrl, string expected)
    {
        var options = new WorkerOptions
        {
            WorkerId = "quartz-worker",
            Transport = new WorkerTransportSettings { Type = MessageTransportType.Grpc },
            Grpc = new GrpcTransportSettings { Endpoint = "https://grpc.milvaion.test", FallbackBaseUrl = fallbackBaseUrl, ApiKey = "key-2" }
        };

        var http = GatewayExternalEventTransport.HttpOptions(options);

        http.UsesHttp.Should().BeTrue();
        http.Http.BaseUrl.Should().Be(expected);
        http.Http.ApiKey.Should().Be("key-2");
        http.InstanceId.Should().Be(options.InstanceId);
    }

    [Theory]
    [InlineData("Http")]
    [InlineData("Grpc")]
    public void AddMilvaionWorkerCore_ShouldAcceptAGatewayForExternalSchedulers(string transport)
    {
        var services = new ServiceCollection();
        services.AddLogging();

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
        {
            ["Worker:WorkerId"] = "quartz-worker",
            ["Worker:Transport:Type"] = transport,
            ["Worker:Http:BaseUrl"] = "http://milvaion.test",
            ["Worker:Http:ApiKey"] = "key",
            ["Worker:Grpc:Endpoint"] = "https://milvaion.test",
            ["Worker:Grpc:ApiKey"] = "key"
        }).Build();

        var act = () => services.AddMilvaionWorkerCore(configuration, requireJobConsumers: false);

        act.Should().NotThrow();
    }

    [Theory]
    [InlineData("12", 12)]
    [InlineData("0", null)]
    [InlineData("-3", null)]
    [InlineData("x", null)]
    public void ReadProject_ShouldReadTheProjectTheGatewayWrote(string value, int? expected)
    {
        var headers = new Dictionary<string, object> { [WorkerGatewayService.ProjectHeader] = JsonSerializer.SerializeToElement(value) };

        WorkerGatewayService.ReadProject(headers).Should().Be(expected);
    }

    [Fact]
    public void ReadProject_ShouldBeNull_WithoutTheHeader()
    {
        WorkerGatewayService.ReadProject(new Dictionary<string, object>()).Should().BeNull();
        WorkerGatewayService.ReadProject(null).Should().BeNull();
    }
}
