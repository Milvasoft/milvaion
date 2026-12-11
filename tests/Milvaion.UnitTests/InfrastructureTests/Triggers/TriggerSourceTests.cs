using FluentAssertions;
using Microsoft.Extensions.Options;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Domain;
using Milvaion.Infrastructure.Services.Triggers;
using Milvaion.Infrastructure.Services.Triggers.Sources;
using Moq;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.InfrastructureTests.Triggers;

/// <summary>
/// The sources of event triggers that need no database: the HTTP request of a polling trigger (with a fake handler, no
/// network), the secrets, the pending job a polling trigger keeps and the pure parts of the checker and the tester.
/// </summary>
public class TriggerSourceTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 11, 8, 0, 0, TimeSpan.Zero);

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Bodies.Add(request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken));

            return await respond(request, cancellationToken);
        }
    }

    private sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK, string mediaType = "application/json")
        => new(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) };

    private static HttpPollingSource Source(StubHandler handler, ISecretResolver resolver = null, int maxBytes = 1024 * 1024)
        => new(new StubFactory(handler),
               new EventTriggerSecrets(resolver ?? Mock.Of<ISecretResolver>()),
               Options.Create(new EventTriggerOptions { MaxResponseBytes = maxBytes }));

    private static WorkflowTrigger Trigger(int projectId = 1) => new() { Id = Guid.NewGuid(), ProjectId = projectId, Name = "t" };

    private static HttpProbeConfig Probe(Action<HttpProbeConfig> change = null)
    {
        var probe = new HttpProbeConfig { Url = "https://example.com/status", TimeoutSeconds = 5 };
        change?.Invoke(probe);
        return probe;
    }

    #region HttpPollingSource

    [Fact]
    public async Task Http_JsonAnswer_ShouldBeParsedIntoTheEvent()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(Json("""{"version":"1.2.3","items":[1,2]}""")));

        var @event = await Source(handler).RequestAsync(Trigger(), Probe(), CancellationToken.None);

        @event["response"]!["status"]!.GetValue<int>().Should().Be(200);
        @event["response"]!["body"]!["version"]!.GetValue<string>().Should().Be("1.2.3");
        @event["response"]!["body"]!["items"]!.AsArray().Count.Should().Be(2);
    }

    [Fact]
    public async Task Http_MalformedJson_ShouldFallBackToText_NotThrow()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(Json("{not json", mediaType: "application/json")));

        var @event = await Source(handler).RequestAsync(Trigger(), Probe(), CancellationToken.None);

        @event["response"]!["body"]!.GetValue<string>().Should().Be("{not json");
    }

    [Fact]
    public async Task Http_PlainText_ShouldStayText()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(Json("OK", mediaType: "text/plain")));

        var @event = await Source(handler).RequestAsync(Trigger(), Probe(), CancellationToken.None);

        @event["response"]!["body"]!.GetValue<string>().Should().Be("OK");
    }

    [Fact]
    public async Task Http_EmptyBody_ShouldGiveANullBody()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));

        var @event = await Source(handler).RequestAsync(Trigger(), Probe(), CancellationToken.None);

        @event["response"]!["status"]!.GetValue<int>().Should().Be(204);
        @event["response"]!["body"].Should().BeNull();
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task Http_NonSuccessStatus_ShouldBeAnEventForTheCondition_NotAnError(HttpStatusCode status)
    {
        var handler = new StubHandler((_, _) => Task.FromResult(Json("""{"error":"x"}""", status)));

        var @event = await Source(handler).RequestAsync(Trigger(), Probe(), CancellationToken.None);

        @event["response"]!["status"]!.GetValue<int>().Should().Be((int)status);
    }

    [Fact]
    public async Task Http_AnswerOverTheLimit_ShouldBeRefused()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(Json(new string('a', 5000), mediaType: "text/plain")));

        var act = () => Source(handler, maxBytes: 1000).RequestAsync(Trigger(), Probe(), CancellationToken.None);

        (await act.Should().ThrowAsync<EventTriggerException>()).WithMessage("*larger than 1000 bytes*");
    }

    [Fact]
    public async Task Http_ATimeout_ShouldBeAnEventTriggerException_WithTheSeconds()
    {
        var handler = new StubHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return null;
        });

        var act = () => Source(handler).RequestAsync(Trigger(), Probe(p => p.TimeoutSeconds = 1), CancellationToken.None);

        (await act.Should().ThrowAsync<EventTriggerException>()).WithMessage("*not answered within 1 seconds*");
    }

    [Fact]
    public async Task Http_CancellationOfTheCaller_ShouldNotBeTurnedIntoATimeoutMessage()
    {
        var handler = new StubHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return null;
        });

        using var cts = new CancellationTokenSource();
        var task = Source(handler).RequestAsync(Trigger(), Probe(p => p.TimeoutSeconds = 60), cts.Token);

        await cts.CancelAsync();

        await task.Invoking(t => t).Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task Http_ConnectionFailure_ShouldBeAnEventTriggerException()
    {
        var handler = new StubHandler((_, _) => throw new HttpRequestException("connection refused"));

        var act = () => Source(handler).RequestAsync(Trigger(), Probe(), CancellationToken.None);

        (await act.Should().ThrowAsync<EventTriggerException>()).WithMessage("*connection refused*");
    }

    [Fact]
    public async Task Http_SetCookieOfTheAnswer_ShouldNotReachTheEvent()
    {
        var handler = new StubHandler((_, _) =>
        {
            var response = Json("{}");
            response.Headers.TryAddWithoutValidation("Set-Cookie", "session=abc");
            response.Headers.TryAddWithoutValidation("X-Version", "7");
            return Task.FromResult(response);
        });

        var @event = await Source(handler).RequestAsync(Trigger(), Probe(), CancellationToken.None);
        var headers = @event["response"]!["headers"]!.AsObject();

        headers.ContainsKey("set-cookie").Should().BeFalse();
        headers["x-version"]!.GetValue<string>().Should().Be("7");
        headers["content-type"]!.GetValue<string>().Should().Contain("application/json");
    }

    [Fact]
    public async Task Http_PostWithJsonBody_ShouldSendItAsJson_AndGetHasNoBody()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(Json("{}")));
        var source = Source(handler);

        await source.RequestAsync(Trigger(), Probe(p => { p.Method = "POST"; p.Body = """{"a":1}"""; }), CancellationToken.None);
        await source.RequestAsync(Trigger(), Probe(p => { p.Method = "GET"; p.Body = """{"a":1}"""; }), CancellationToken.None);

        handler.Requests[0].Method.Should().Be(HttpMethod.Post);
        handler.Requests[0].Content!.Headers.ContentType!.MediaType.Should().Be("application/json");
        handler.Bodies[0].Should().Be("""{"a":1}""");
        handler.Bodies[1].Should().BeNull("a GET sends no body");
    }

    [Fact]
    public async Task Http_PostWithTextBody_ShouldSendItAsText()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(Json("{}")));

        await Source(handler).RequestAsync(Trigger(), Probe(p => { p.Method = "POST"; p.Body = "ping"; }), CancellationToken.None);

        handler.Requests[0].Content!.Headers.ContentType!.MediaType.Should().Be("text/plain");
    }

    [Fact]
    public async Task Http_ContentTypeHeader_ShouldGoToTheBody_NotTheRequest()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(Json("{}")));

        await Source(handler).RequestAsync(Trigger(),
                                           Probe(p => { p.Method = "POST"; p.Body = "x=1"; p.Headers["Content-Type"] = "application/x-www-form-urlencoded"; p.Headers["Accept"] = "application/json"; }),
                                           CancellationToken.None);

        handler.Requests[0].Content!.Headers.ContentType!.MediaType.Should().Be("application/x-www-form-urlencoded");
        handler.Requests[0].Headers.Accept.ToString().Should().Be("application/json");
    }

    [Fact]
    public async Task Http_SecretHeader_ShouldBeSent_ButNeverAppearInTheEvent()
    {
        var resolver = new Mock<ISecretResolver>();
        resolver.Setup(r => r.ResolveAsync("{{secret:db:api-token}}", 7, It.IsAny<CancellationToken>())).ReturnsAsync("Bearer s3cr3t-value");
        var handler = new StubHandler((_, _) => Task.FromResult(Json("""{"ok":true}""")));

        var @event = await Source(handler, resolver.Object).RequestAsync(Trigger(projectId: 7), Probe(p => p.SecretHeaders["Authorization"] = "api-token"), CancellationToken.None);

        handler.Requests[0].Headers.GetValues("Authorization").Single().Should().Be("Bearer s3cr3t-value");
        @event.ToJsonString().Should().NotContain("s3cr3t-value");
    }

    [Fact]
    public async Task Http_SecretOfAnotherProject_ShouldBeAskedWithTheTriggersProject()
    {
        var resolver = new Mock<ISecretResolver>();
        resolver.Setup(r => r.ResolveAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync("v");
        var handler = new StubHandler((_, _) => Task.FromResult(Json("{}")));

        await Source(handler, resolver.Object).RequestAsync(Trigger(projectId: 42), Probe(p => p.SecretHeaders["Authorization"] = "tok"), CancellationToken.None);

        resolver.Verify(r => r.ResolveAsync(It.IsAny<string>(), 42, It.IsAny<CancellationToken>()), Times.Once);
        resolver.Verify(r => r.ResolveAsync(It.IsAny<string>(), It.Is<int>(p => p != 42), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Http_MissingSecret_ShouldBeAMessageThatNamesTheSecretButNotAValue()
    {
        var resolver = new Mock<ISecretResolver>();
        resolver.Setup(r => r.ResolveAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>())).ThrowsAsync(new SecretResolutionException(["nope"], new Dictionary<string, string>()));
        var handler = new StubHandler((_, _) => Task.FromResult(Json("{}")));

        var act = () => Source(handler, resolver.Object).RequestAsync(Trigger(), Probe(p => p.SecretHeaders["Authorization"] = "nope"), CancellationToken.None);

        (await act.Should().ThrowAsync<EventTriggerException>()).WithMessage("The secret 'nope' cannot be read.");
        handler.Requests.Should().BeEmpty("nothing is sent without its credentials");
    }

    #endregion

    #region EventTriggerSecrets

    [Fact]
    public async Task Secrets_WithSecretsTurnedOff_ShouldRefuse_NotUseTheReference()
    {
        var resolver = new Mock<ISecretResolver>();
        resolver.Setup(r => r.ResolveAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync((string text, int _, CancellationToken _) => text);

        var act = () => new EventTriggerSecrets(resolver.Object).GetAsync(Trigger(), "pw", CancellationToken.None);

        (await act.Should().ThrowAsync<EventTriggerException>()).WithMessage("*secrets are turned off*");
    }

    [Fact]
    public async Task Secrets_ShouldUnescapeJsonEscapedValues()
    {
        var resolver = new Mock<ISecretResolver>();
        resolver.Setup(r => r.ResolveAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync("a\\\"b\\\\c");

        (await new EventTriggerSecrets(resolver.Object).GetAsync(Trigger(), "pw", CancellationToken.None)).Should().Be("a\"b\\c");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Secrets_WithoutAName_ShouldGiveNull_AndNotAskTheResolver(string name)
    {
        var resolver = new Mock<ISecretResolver>(MockBehavior.Strict);

        (await new EventTriggerSecrets(resolver.Object).GetAsync(Trigger(), name, CancellationToken.None)).Should().BeNull();
    }

    #endregion

    #region Pending job state

    [Fact]
    public void JobState_ShouldRoundTrip()
    {
        var pending = new JobPollingSource.PendingJob(Guid.NewGuid(), new DateTime(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc));

        JobPollingSource.ReadState(JobPollingSource.WriteState(pending)).Should().Be(pending);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("{\"occurrenceId\":\"nope\"}")]
    [InlineData("{\"unknown\":1}")]
    public void JobState_ThatIsEmptyOrBroken_ShouldBeNoPendingJob(string state)
    {
        JobPollingSource.ReadState(state).Should().BeNull();
    }

    [Fact]
    public void JobState_OfNoJob_ShouldWriteNull()
    {
        JobPollingSource.WriteState(null).Should().BeNull();
    }

    #endregion

    #region NewValue and Evaluate

    private static PollingTriggerConfig Polling(string dedupeKey = null, string condition = null) => new() { DedupeKey = dedupeKey, Condition = condition };

    [Fact]
    public void NewValue_WithoutADedupeKey_ShouldAlwaysBeNew_AndKeepTheWatermark()
    {
        var (isNew, watermark) = EventTriggerChecker.NewValue(Polling(), new JsonObject(), "old", _now);

        isNew.Should().BeTrue();
        watermark.Should().Be("old");
    }

    [Fact]
    public void NewValue_FirstRunWithoutAWatermark_ShouldBeNew()
    {
        var (isNew, watermark) = EventTriggerChecker.NewValue(Polling("{{ input.response.body.version }}"), JsonNode.Parse("""{"response":{"body":{"version":"1"}}}"""), null, _now);

        isNew.Should().BeTrue();
        watermark.Should().Be("\"1\"");
    }

    [Fact]
    public void NewValue_TheSameValueTwice_ShouldNotBeNewTheSecondTime()
    {
        var @event = JsonNode.Parse("""{"response":{"body":{"version":"1"}}}""");
        var config = Polling("{{ input.response.body.version }}");

        var (_, watermark) = EventTriggerChecker.NewValue(config, @event, null, _now);
        var (isNew, _) = EventTriggerChecker.NewValue(config, @event, watermark, _now);

        isNew.Should().BeFalse();
    }

    [Fact]
    public void NewValue_AValueThatIsNotThereAnyMore_ShouldBeNullAndDifferFromAWatermark()
    {
        var (isNew, watermark) = EventTriggerChecker.NewValue(Polling("{{ input.response.body.version }}"), JsonNode.Parse("""{"response":{"body":{}}}"""), "\"1\"", _now);

        isNew.Should().BeTrue();
        watermark.Should().BeNull();
    }

    [Fact]
    public void NewValue_AVeryLongValue_ShouldBeHashedToFitTheWatermarkColumn()
    {
        var @event = new JsonObject { ["v"] = new string('x', EventTriggerStore.MaxErrorLength + 50) };

        var (_, watermark) = EventTriggerChecker.NewValue(Polling("{{ input.v }}"), @event, null, _now);

        watermark.Length.Should().BeLessThanOrEqualTo(EventTriggerStore.MaxErrorLength);
        EventTriggerChecker.NewValue(Polling("{{ input.v }}"), @event, watermark, _now).IsNew.Should().BeFalse("the hash is stable");
    }

    [Fact]
    public void NewValue_WithAnExpressionThatCannotBeEvaluated_ShouldThrowFormatException()
    {
        var act = () => EventTriggerChecker.NewValue(Polling("{{ input.a.b.c(1) }}"), new JsonObject(), null, _now);

        act.Should().Throw<FormatException>();
    }

    [Fact]
    public void Evaluate_ConditionThatMatchesNothing_ShouldBeNotMet_AndHaveNoInput()
    {
        var result = EventTriggerTester.Evaluate(Polling(condition: "{{ input.response.status == 500 }}"), JsonNode.Parse("""{"response":{"status":200}}"""), _now);

        result.ConditionMet.Should().BeFalse();
        result.Input.Should().BeNull();
        result.Error.Should().BeNull();
    }

    [Fact]
    public void Evaluate_ConditionThatIsNotABoolean_ShouldReportTheErrorInsteadOfThrowing()
    {
        var result = EventTriggerTester.Evaluate(Polling(condition: "{{ input.response.status }}"), JsonNode.Parse("""{"response":{"status":200}}"""), _now);

        result.ConditionMet.Should().BeFalse();
        result.Error.Should().Contain("not true or false");
    }

    [Fact]
    public void Evaluate_WithoutATemplate_TheEventIsTheInput()
    {
        var @event = JsonNode.Parse("""{"a":1}""");

        var result = EventTriggerTester.Evaluate(Polling(), @event, _now);

        result.ConditionMet.Should().BeTrue();
        result.Input!.ToJsonString().Should().Be("""{"a":1}""");
        result.Input.Should().NotBeSameAs(@event, "the input is a copy");
    }

    [Fact]
    public void Evaluate_WithATemplate_ShouldBuildTheInputFromTheEvent()
    {
        var config = Polling();
        config.InputTemplate = JsonNode.Parse("""{"version":"{{ input.response.body.v }}","fixed":3}""")!.AsObject();

        var result = EventTriggerTester.Evaluate(config, JsonNode.Parse("""{"response":{"body":{"v":"9"}}}"""), _now);

        result.Input!["version"]!.GetValue<string>().Should().Be("9");
        result.Input["fixed"]!.GetValue<int>().Should().Be(3);
    }

    #endregion

    #region FoundFile

    [Fact]
    public void FoundFile_Key_ShouldChangeWhenTheFileIsWrittenAgain_AndNotOtherwise()
    {
        var at = new DateTime(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc);
        var file = new FoundFile("/in/a.csv", "a.csv", 10, at, null);

        file.Key.Should().Be(new FoundFile("/in/a.csv", "a.csv", 10, at, null).Key);
        file.Key.Should().NotBe(new FoundFile("/in/a.csv", "a.csv", 11, at, null).Key, "it grew while being written");
        file.Key.Should().NotBe(new FoundFile("/in/a.csv", "a.csv", 10, at.AddSeconds(1), null).Key, "it was touched");
        file.Key.Should().NotBe(new FoundFile("/in/a.csv", "a.csv", 10, at, "etag").Key);
        file.Key.Length.Should().BeLessThanOrEqualTo(200, "it is a key column");
    }

    [Fact]
    public void FoundFile_Key_OfAVeryLongPath_ShouldStillFitTheKeyColumn()
    {
        new FoundFile("/in/" + new string('d', 500) + "/a.csv", "a.csv", 1, DateTime.UtcNow, null).Key.Length.Should().BeLessThanOrEqualTo(200);
    }

    #endregion
}
