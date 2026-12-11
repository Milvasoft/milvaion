using FluentAssertions;
using Milvaion.Application.Audit;
using Milvaion.Domain.Enums;
using Milvaion.Infrastructure.Services.Audit;
using System.Net;
using System.Text.Json.Nodes;
using static Milvaion.UnitTests.InfrastructureTests.Audit.AuditTestSupport;

namespace Milvaion.UnitTests.InfrastructureTests.Audit;

[Trait("Infrastructure Unit Tests", "Audit HTTP and OTLP senders: body formats, credential header, failures. A fake handler, no network.")]
public class AuditHttpSenderTests
{
    private const string _secret = "Splunk 11111111-2222-3333-4444-555555555555";

    private static AuditForwarderSettings Http(HttpAuditFormat format = HttpAuditFormat.JsonArray, string headerName = "Authorization", string headerValue = _secret) => new()
    {
        Url = "https://siem.example.com/ingest",
        HttpFormat = format,
        AuthHeaderName = headerName,
        AuthHeaderValue = headerValue
    };

    [Fact]
    public async Task Create_WithAnUnknownType_ShouldThrowADeliveryException()
    {
        var act = () => AuditSenders.Create((AuditForwarderType)99, new AuditForwarderSettings(), Factory(FakeHandler.Status(HttpStatusCode.OK)));

        act.Should().Throw<AuditDeliveryException>().WithMessage("*Unknown forwarder type*");
        await Task.CompletedTask;
    }

    [Theory]
    [InlineData(AuditForwarderType.Syslog, typeof(SyslogAuditSender))]
    [InlineData(AuditForwarderType.Http, typeof(HttpAuditSender))]
    [InlineData(AuditForwarderType.Otlp, typeof(OtlpAuditSender))]
    public void Create_ShouldReturnTheSenderOfTheType(AuditForwarderType type, Type expected)
        => AuditSenders.Create(type, new AuditForwarderSettings(), Factory(FakeHandler.Status(HttpStatusCode.OK))).Should().BeOfType(expected);

    [Theory]
    [InlineData("https://otel.example.com", "https://otel.example.com/v1/logs")]
    [InlineData("https://otel.example.com/", "https://otel.example.com/v1/logs")]
    [InlineData("https://otel.example.com////", "https://otel.example.com/v1/logs")]
    [InlineData("https://otel.example.com/v1/logs", "https://otel.example.com/v1/logs")]
    [InlineData("https://otel.example.com/V1/LOGS/", "https://otel.example.com/V1/LOGS")]
    [InlineData("https://otel.example.com/collector", "https://otel.example.com/collector/v1/logs")]
    public void OtlpLogsUrl_ShouldAddThePathOnlyWhenMissing(string input, string expected)
        => AuditSenders.OtlpLogsUrl(input).Should().Be(expected);

    [Fact]
    public async Task JsonArray_ShouldPostOneArrayInOrder_WithJsonContentType()
    {
        var handler = FakeHandler.Status(HttpStatusCode.OK);

        await new HttpAuditSender(Http(), Factory(handler)).SendAsync([Event(1), Event(2), Event(3)], default);

        var call = handler.Calls.Should().ContainSingle().Subject;

        call.ContentType.Should().Be("application/json");
        call.Request.Method.Should().Be(HttpMethod.Post);
        call.Request.RequestUri.ToString().Should().Be("https://siem.example.com/ingest");

        var array = JsonNode.Parse(call.Body).AsArray();

        array.Select(n => (long)n["chainIndex"]).Should().Equal(1, 2, 3);
    }

    [Fact]
    public async Task JsonArray_WithNoEvents_ShouldPostAnEmptyArray()
    {
        var handler = FakeHandler.Status(HttpStatusCode.OK);

        await new HttpAuditSender(Http(), Factory(handler)).SendAsync([], default);

        handler.Calls.Single().Body.Should().Be("[]");
    }

    [Fact]
    public async Task JsonLines_ShouldPostOneObjectPerLine_AndKeepNewlinesInValuesEscaped()
    {
        var handler = FakeHandler.Status(HttpStatusCode.OK);

        await new HttpAuditSender(Http(HttpAuditFormat.JsonLines), Factory(handler)).SendAsync([Event(1, userAgent: "line1\nline2\r\nline3"), Event(2)], default);

        var call = handler.Calls.Single();
        var lines = call.Body.Split('\n');

        call.ContentType.Should().Be("application/x-ndjson");
        lines.Should().HaveCount(2, "a newline inside a value must not split the record");
        JsonNode.Parse(lines[0])["userAgent"].ToString().Should().Be("line1\nline2\r\nline3");
        JsonNode.Parse(lines[1])["chainIndex"].GetValue<long>().Should().Be(2);
    }

    [Fact]
    public async Task SplunkHec_ShouldWrapEachEvent_WithIndexAndSourceType()
    {
        var settings = Http(HttpAuditFormat.SplunkHec);

        settings.SplunkIndex = "audit";
        settings.SplunkSourceType = "my:type";

        var handler = FakeHandler.Status(HttpStatusCode.OK);

        await new HttpAuditSender(settings, Factory(handler)).SendAsync([Event(1), Event(2)], default);

        var lines = handler.Calls.Single().Body.Split('\n');

        lines.Should().HaveCount(2);

        var first = JsonNode.Parse(lines[0]);

        first["index"].ToString().Should().Be("audit");
        first["sourcetype"].ToString().Should().Be("my:type");
        first["source"].ToString().Should().Be("milvaion");
        first["event"]["chainIndex"].GetValue<long>().Should().Be(1);
        first["time"].GetValue<double>().Should().BeApproximately(1796981415.123, 0.001);
    }

    [Fact]
    public async Task SplunkHec_WithBlankIndexAndSourceType_ShouldUseTheDefaults()
    {
        var settings = Http(HttpAuditFormat.SplunkHec);

        settings.SplunkIndex = "  ";
        settings.SplunkSourceType = "";

        var handler = FakeHandler.Status(HttpStatusCode.OK);

        await new HttpAuditSender(settings, Factory(handler)).SendAsync([Event()], default);

        var envelope = JsonNode.Parse(handler.Calls.Single().Body);

        envelope.AsObject().ContainsKey("index").Should().BeFalse();
        envelope["sourcetype"].ToString().Should().Be("milvaion:audit");
    }

    [Fact]
    public async Task Otlp_ShouldPostToTheLogsPath_WithOneRecordPerEvent()
    {
        var handler = FakeHandler.Status(HttpStatusCode.OK);
        var settings = new AuditForwarderSettings { Url = "http://collector.example.com:4318/" };

        await new OtlpAuditSender(settings, Factory(handler)).SendAsync([Event(1), Event(2, outcome: AuditOutcome.Denied)], default);

        var call = handler.Calls.Single();

        call.Request.RequestUri.ToString().Should().Be("http://collector.example.com:4318/v1/logs");
        call.ContentType.Should().Be("application/json");

        var records = JsonNode.Parse(call.Body)["resourceLogs"][0]["scopeLogs"][0]["logRecords"].AsArray();

        records.Should().HaveCount(2);
        records[1]["severityText"].ToString().Should().Be("WARN");
    }

    [Fact]
    public async Task Credential_ShouldBeSentInTheNamedHeader_WithTrimmedName_AndAUserAgent()
    {
        var handler = FakeHandler.Status(HttpStatusCode.OK);

        await new HttpAuditSender(Http(headerName: "  DD-API-KEY  ", headerValue: "abc123"), Factory(handler)).SendAsync([Event()], default);

        var request = handler.Calls.Single().Request;

        request.Headers.GetValues("DD-API-KEY").Should().Equal("abc123");
        request.Headers.UserAgent.ToString().Should().StartWith("Milvaion/");
    }

    [Theory]
    [InlineData(null, "value")]
    [InlineData("", "value")]
    [InlineData("   ", "value")]
    [InlineData("Authorization", null)]
    [InlineData("Authorization", "")]
    public async Task Credential_WithAnEmptyNameOrValue_ShouldNotSendAnyAuthHeader(string name, string value)
    {
        var handler = FakeHandler.Status(HttpStatusCode.OK);

        await new HttpAuditSender(Http(headerName: name, headerValue: value), Factory(handler)).SendAsync([Event()], default);

        var request = handler.Calls.Single().Request;

        request.Headers.Contains("Authorization").Should().BeFalse();
        request.Headers.Select(h => h.Key).Should().BeEquivalentTo(["User-Agent"]);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "Internal Server Error")]
    [InlineData(HttpStatusCode.TooManyRequests, "Too Many Requests")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "Service Unavailable")]
    [InlineData(HttpStatusCode.Unauthorized, "Unauthorized")]
    [InlineData(HttpStatusCode.Redirect, "Found")]
    public async Task NonSuccessStatus_ShouldThrow_WithTheStatusAndNeverTheCredential(HttpStatusCode code, string reason)
    {
        var handler = FakeHandler.Status(code, reason);
        var settings = Http();

        var act = () => new HttpAuditSender(settings, Factory(handler)).SendAsync([Event()], default);

        var ex = (await act.Should().ThrowAsync<AuditDeliveryException>()).Which;

        ex.Message.Should().Contain($"HTTP {(int)code} {reason}");
        ex.Message.Should().NotContain(_secret).And.NotContain(settings.Url);
        ex.ToString().Should().NotContain(_secret);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Created)]
    [InlineData(HttpStatusCode.Accepted)]
    [InlineData(HttpStatusCode.NoContent)]
    public async Task AnyTwoHundred_ShouldCountAsDelivered(HttpStatusCode code)
    {
        var act = () => new HttpAuditSender(Http(), Factory(FakeHandler.Status(code))).SendAsync([Event()], default);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ConnectionFailure_ShouldBecomeADeliveryException_WithTheInnerExceptionKept_AndNoSecret()
    {
        var handler = new FakeHandler((_, _, _) => throw new HttpRequestException(HttpRequestError.ConnectionError, "boom"));

        var act = () => new HttpAuditSender(Http(), Factory(handler)).SendAsync([Event()], default);

        var ex = (await act.Should().ThrowAsync<AuditDeliveryException>()).Which;

        ex.Message.Should().Be("Connection failed: ConnectionError.");
        ex.InnerException.Should().BeOfType<HttpRequestException>();
        ex.Message.Should().NotContain(_secret);
    }

    [Fact]
    public async Task ConnectionFailure_WithAnUnknownReason_ShouldUseTheExceptionMessage()
    {
        var handler = new FakeHandler((_, _, _) => throw new HttpRequestException("No such host is known"));

        var act = () => new HttpAuditSender(Http(), Factory(handler)).SendAsync([Event()], default);

        (await act.Should().ThrowAsync<AuditDeliveryException>()).Which.Message.Should().Be("No such host is known");
    }

    [Fact]
    public async Task InternalTimeout_ShouldBecomeADeliveryException()
    {
        // A handler that gives up the way HttpClient does when its token fires, without the caller having cancelled.
        var handler = new FakeHandler((_, _, _) => throw new TaskCanceledException("timed out"));

        var act = () => new HttpAuditSender(Http(), Factory(handler)).SendAsync([Event()], default);

        (await act.Should().ThrowAsync<AuditDeliveryException>()).Which.Message.Should().Be("No answer within 20 seconds.");
    }

    [Fact]
    public async Task CallerCancellation_ShouldPropagateAsCancellation_NotAsADeliveryFailure()
    {
        using var cts = new CancellationTokenSource();
        var handler = new FakeHandler(async (_, _, token) =>
        {
            await cts.CancelAsync();
            token.ThrowIfCancellationRequested();

            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var act = () => new HttpAuditSender(Http(), Factory(handler)).SendAsync([Event()], cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task VeryLongValues_ShouldBeSentWholeInTheBody()
    {
        var handler = FakeHandler.Status(HttpStatusCode.OK);
        var longAgent = new string('x', 200_000);

        await new HttpAuditSender(Http(HttpAuditFormat.JsonLines), Factory(handler)).SendAsync([Event(userAgent: longAgent)], default);

        JsonNode.Parse(handler.Calls.Single().Body)["userAgent"].ToString().Should().HaveLength(200_000);
    }

    [Fact]
    public async Task UnicodeAndQuotes_ShouldSurviveTheRoundTrip()
    {
        var handler = FakeHandler.Status(HttpStatusCode.OK);

        await new HttpAuditSender(Http(), Factory(handler)).SendAsync([Event(userName: "Buğra \"the\" \\ Kösen 🚀")], default);

        JsonNode.Parse(handler.Calls.Single().Body)[0]["userName"].ToString().Should().Be("Buğra \"the\" \\ Kösen 🚀");
    }

    [Fact]
    public async Task EmptyOptionalFields_ShouldNotBreakTheBody()
    {
        var handler = FakeHandler.Status(HttpStatusCode.OK);
        var bare = new AuditEvent { Id = 1, ChainIndex = 1, Time = DateTimeOffset.UnixEpoch };

        await new HttpAuditSender(Http(HttpAuditFormat.JsonLines), Factory(handler)).SendAsync([bare], default);
        await new OtlpAuditSender(new AuditForwarderSettings { Url = "https://o.example.com" }, Factory(handler)).SendAsync([bare], default);

        handler.Calls.Should().HaveCount(2);
        JsonNode.Parse(handler.Calls[0].Body).Should().NotBeNull();
        JsonNode.Parse(handler.Calls[1].Body).Should().NotBeNull();
    }

    [Fact]
    public async Task Credential_InAHeaderTheRequestCannotCarry_ShouldNotBeDroppedSilently()
    {
        var handler = FakeHandler.Status(HttpStatusCode.OK);
        var send = () => new HttpAuditSender(Http(headerName: "Content-Type", headerValue: "secret-token-value"), Factory(handler)).SendAsync([Event()], default);

        try
        {
            await send();
        }
        catch (AuditDeliveryException)
        {
            return; // Refusing is fine too.
        }

        var request = handler.Calls.Single().Request;
        var carried = request.Headers.SelectMany(h => h.Value).Concat(request.Content.Headers.SelectMany(h => h.Value));

        carried.Should().Contain("secret-token-value");
    }
}
