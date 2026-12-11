using Milvaion.Application.Audit;
using Milvaion.Domain.Enums;
using Moq;
using System.Net;
using System.Net.Sockets;

namespace Milvaion.UnitTests.InfrastructureTests.Audit;

/// <summary>
/// A message handler that records what it was sent and answers with whatever the test says. No network is touched.
/// </summary>
internal sealed class FakeHandler(Func<HttpRequestMessage, string, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    public List<(HttpRequestMessage Request, string Body, string ContentType)> Calls { get; } = [];

    public static FakeHandler Status(HttpStatusCode code, string reason = null)
        => new((_, _, _) => Task.FromResult(new HttpResponseMessage(code) { ReasonPhrase = reason }));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // The sender disposes the request after the call: keep a copy of what matters.
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);

        Calls.Add((request, body, request.Content?.Headers.ContentType?.MediaType));

        return await respond(request, body, cancellationToken);
    }
}

internal static class AuditTestSupport
{
    public static IHttpClientFactory Factory(HttpMessageHandler handler)
    {
        var mock = new Mock<IHttpClientFactory>();

        mock.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler, disposeHandler: false));

        return mock.Object;
    }

    public static AuditEvent Event(int index = 1, string userName = "ali", string userAgent = "Mozilla/5.0", string details = null, AuditOutcome outcome = AuditOutcome.Success, UserActivity activity = UserActivity.UpdateScheduledJob) => new()
    {
        Id = index,
        ChainIndex = index,
        Time = new DateTimeOffset(2026, 12, 11, 9, 30, 15, 123, TimeSpan.Zero),
        Activity = activity,
        UserName = userName,
        ActorType = AuditActorType.User,
        IpAddress = "10.0.0.5",
        UserAgent = userAgent,
        TargetType = "ScheduledJob",
        TargetId = "0193",
        Outcome = outcome,
        CorrelationId = "4bf92f3577b34da6a3ce929d0e0e4736",
        Details = details ?? """{"reason":"x"}""",
        Hash = new string('a', 64)
    };

    public static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);

        probe.Start();

        var port = ((IPEndPoint)probe.LocalEndpoint).Port;

        probe.Stop();

        return port;
    }
}
