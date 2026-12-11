using FluentAssertions;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Core;
using Milvasoft.Milvaion.Sdk.Worker.KeyValue;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.WorkerSdkTests;

[Trait("SDK Unit Tests", "Worker key/value client unit tests.")]
public class WorkerKvClientTests
{
    private const string _entryJson = """{"namespace":"orders","key":"last-id","value":42,"version":3,"expiresAt":"2026-12-31T10:00:00Z"}""";

    private static string Ok(string data = _entryJson) => $$"""{"isSuccess":true,"messages":[],"data":{{data}}}""";

    private static string Error(string message, string data = "null") => $$"""{"isSuccess":false,"messages":[{"message":"{{message}}"}],"data":{{data}}}""";

    private static (WorkerKvClient Client, FakeHandler Handler) NewClient(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var handler = new FakeHandler(respond);

        return (WorkerKvClient.Create("http://api:5000/", "secret-key", handler), handler);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    #region Reads

    [Fact]
    public async Task GetEntry_ShouldSendTheApiKey_EscapeTheKeyAndNamespace_AndParseTheEntry()
    {
        var (client, handler) = NewClient(_ => Json(HttpStatusCode.OK, Ok()));

        var entry = await client.GetEntryAsync("a/b c@x", "orders");

        entry.Should().NotBeNull();
        entry.Namespace.Should().Be("orders");
        entry.Key.Should().Be("last-id");
        entry.Version.Should().Be(3);
        entry.Value!.GetValue<int>().Should().Be(42);
        entry.ExpiresAt.Should().NotBeNull();

        var request = handler.Requests.Single();
        request.Method.Should().Be("GET");
        request.Path.Should().Be("/api/v1/kv/entry");
        request.Query.Should().Be("?key=a%2Fb%20c%40x&namespace=orders");
        request.ApiKey.Should().Be("secret-key");
    }

    [Fact]
    public async Task GetEntry_WithoutNamespace_ShouldLeaveItOutOfTheQuery()
    {
        var (client, handler) = NewClient(_ => Json(HttpStatusCode.OK, Ok()));

        await client.GetEntryAsync("k");
        await client.GetEntryAsync("k", "   ");

        handler.Requests.Should().OnlyContain(r => r.Query == "?key=k");
    }

    [Fact]
    public async Task Get_OfAMissingKey_ShouldGiveNullAndDefault_NotAnException()
    {
        var (client, _) = NewClient(_ => Json(HttpStatusCode.OK, Error("NotFound: no such key")));

        (await client.GetEntryAsync("missing")).Should().BeNull();
        (await client.GetAsync<string>("missing")).Should().BeNull();
        (await client.GetAsync<int>("missing")).Should().Be(0);
    }

    [Fact]
    public async Task Get_ShouldDeserializeTheValueToTheRequestedType()
    {
        var (client, _) = NewClient(_ => Json(HttpStatusCode.OK, Ok("""{"namespace":"default","key":"k","value":{"name":"Ada","age":36},"version":1}""")));

        var person = await client.GetAsync<Person>("k");

        person.Should().BeEquivalentTo(new Person("Ada", 36));
    }

    [Fact]
    public async Task Get_OfAnEntryWithANullValue_ShouldGiveDefault()
    {
        var (client, _) = NewClient(_ => Json(HttpStatusCode.OK, Ok("""{"namespace":"default","key":"k","value":null,"version":1}""")));

        (await client.GetAsync<int>("k")).Should().Be(0);
        (await client.GetEntryAsync("k")).ExpiresAt.Should().BeNull();
    }

    #endregion

    #region Writes

    [Fact]
    public async Task Set_ShouldPutTheBody_RoundTtlUpToWholeSeconds_AndSendTheExpectedVersion()
    {
        var (client, handler) = NewClient(_ => Json(HttpStatusCode.OK, Ok()));

        var entry = await client.SetAsync("last-id", new { id = 7 }, TimeSpan.FromSeconds(1.2), expectedVersion: 2, @namespace: "orders");

        entry.Version.Should().Be(3);

        var request = handler.Requests.Single();
        request.Method.Should().Be("PUT");
        request.Path.Should().Be("/api/v1/kv/entry");

        var body = JsonNode.Parse(request.Body)!;
        body["namespace"]!.GetValue<string>().Should().Be("orders");
        body["key"]!.GetValue<string>().Should().Be("last-id");
        body["value"]!["id"]!.GetValue<int>().Should().Be(7);
        body["ttlSeconds"]!.GetValue<long>().Should().Be(2);
        body["expectedVersion"]!.GetValue<long>().Should().Be(2);
    }

    [Fact]
    public async Task Set_WithoutTtlOrVersion_ShouldSendNulls()
    {
        var (client, handler) = NewClient(_ => Json(HttpStatusCode.OK, Ok()));

        await client.SetAsync("k", "v");

        var body = JsonNode.Parse(handler.Requests.Single().Body)!.AsObject();
        body["ttlSeconds"].Should().BeNull();
        body["expectedVersion"].Should().BeNull();
        body["value"]!.GetValue<string>().Should().Be("v");
    }

    [Fact]
    public async Task Set_WhenTheApiAnswersNotFound_ShouldThrow()
    {
        var (client, _) = NewClient(_ => Json(HttpStatusCode.OK, Error("NotFound: x")));

        var act = () => client.SetAsync("k", 1);

        (await act.Should().ThrowAsync<MilvaionKvException>()).Which.Message.Should().Contain("could not be set");
    }

    [Fact]
    public async Task Set_ThatLosesTheVersionRace_ShouldThrowAConflictWithTheCurrentEntry()
    {
        var (client, _) = NewClient(_ => Json(HttpStatusCode.OK, Error("VersionConflict: expected 0 but found 3", _entryJson)));

        var act = () => client.SetAsync("last-id", 1, expectedVersion: 0);

        var conflict = (await act.Should().ThrowAsync<KvVersionConflictException>()).Which;
        conflict.StatusCode.Should().Be(HttpStatusCode.Conflict);
        conflict.Message.Should().Be("expected 0 but found 3");
        conflict.Current.Version.Should().Be(3);
        conflict.Should().BeAssignableTo<MilvaionKvException>();
    }

    [Fact]
    public async Task Conflict_WithoutCurrentEntry_ShouldHaveNullCurrent()
    {
        var (client, _) = NewClient(_ => Json(HttpStatusCode.Conflict, Error("VersionConflict: gone")));

        var act = () => client.DeleteAsync("k", expectedVersion: 5);

        (await act.Should().ThrowAsync<KvVersionConflictException>()).Which.Current.Should().BeNull();
    }

    [Fact]
    public async Task Increment_ShouldPostTheAmount_AndReturnTheNewNumber()
    {
        var (client, handler) = NewClient(_ => Json(HttpStatusCode.OK, Ok("""{"namespace":"default","key":"hits","value":3.5,"version":2}""")));

        var result = await client.IncrementAsync("hits", 2.5m, TimeSpan.FromMinutes(1));

        result.Should().Be(3.5m);

        var request = handler.Requests.Single();
        request.Method.Should().Be("POST");
        request.Path.Should().Be("/api/v1/kv/entry/increment");

        var body = JsonNode.Parse(request.Body)!;
        body["by"]!.GetValue<decimal>().Should().Be(2.5m);
        body["ttlSeconds"]!.GetValue<long>().Should().Be(60);
    }

    [Fact]
    public async Task Increment_WhenTheApiRefuses_ShouldSurfaceItsMessage()
    {
        var (client, _) = NewClient(_ => Json(HttpStatusCode.OK, Error("Only a number can be incremented.")));

        var act = () => client.IncrementAsync("name");

        (await act.Should().ThrowAsync<MilvaionKvException>()).Which.Message.Should().Be("Only a number can be incremented.");
    }

    #endregion

    #region Delete

    [Fact]
    public async Task Delete_ShouldReportWhetherTheKeyExisted()
    {
        var calls = 0;
        var (client, handler) = NewClient(_ => Json(HttpStatusCode.OK, ++calls == 1 ? Ok() : Error("NotFound: gone")));

        (await client.DeleteAsync("k", expectedVersion: 3, @namespace: "orders")).Should().BeTrue();
        (await client.DeleteAsync("k")).Should().BeFalse("deleting a missing key is not an error");

        handler.Requests[0].Method.Should().Be("DELETE");
        handler.Requests[0].Query.Should().Be("?key=k&namespace=orders&expectedVersion=3");
        handler.Requests[1].Query.Should().Be("?key=k");
    }

    #endregion

    #region Error mapping

    [Fact]
    public async Task ServerError_WithAnApiBody_ShouldSurfaceTheApisMessageAndStatus()
    {
        var (client, _) = NewClient(_ => Json(HttpStatusCode.InternalServerError, Error("The database is down.")));

        var act = () => client.GetEntryAsync("k");

        var ex = (await act.Should().ThrowAsync<MilvaionKvException>()).Which;
        ex.Message.Should().Be("The database is down.");
        ex.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "text/html", "<html>Bad gateway</html>")]
    [InlineData(HttpStatusCode.NotFound, "text/plain", "nothing here")]
    [InlineData(HttpStatusCode.Conflict, "application/json", "")]
    [InlineData(HttpStatusCode.BadGateway, "application/json", "not json at all")]
    [InlineData(HttpStatusCode.OK, "application/json", "null")]
    public async Task ResponseThatIsNotTheApiWrapper_ShouldBecomeAnExceptionNamingTheStatus(HttpStatusCode status, string contentType, string body)
    {
        var (client, _) = NewClient(_ => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, contentType) });

        var act = () => client.GetEntryAsync("k");

        var ex = (await act.Should().ThrowAsync<MilvaionKvException>()).Which;
        ex.Message.Should().Contain(((int)status).ToString());
        ex.StatusCode.Should().Be(status);
    }

    [Fact]
    public async Task FailureWithoutAMessage_ShouldFallBackToTheStatus()
    {
        var (client, _) = NewClient(_ => Json(HttpStatusCode.BadRequest, """{"isSuccess":false,"messages":[],"data":null}"""));

        var act = () => client.SetAsync("k", 1);

        var ex = (await act.Should().ThrowAsync<MilvaionKvException>()).Which;
        ex.Message.Should().Contain("400");
        ex.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task UnreachableApi_ShouldBecomeAKvException_WithTheInnerException()
    {
        var (client, _) = NewClient(_ => throw new HttpRequestException("connection refused"));

        var act = () => client.GetEntryAsync("k");

        var ex = (await act.Should().ThrowAsync<MilvaionKvException>()).Which;
        ex.Message.Should().Contain("could not be reached").And.Contain("connection refused");
        ex.InnerException.Should().BeOfType<HttpRequestException>();
        ex.StatusCode.Should().BeNull();
    }

    [Fact]
    public async Task SlowApi_ShouldTimeOut_WithAKvException()
    {
        var handler = new FakeHandler(_ => throw new InvalidOperationException()) { Delay = true };
        var client = WorkerKvClient.Create("http://api:5000", "k", handler);

        // The public timeout has a floor of one second; shorten it so the test stays quick.
        typeof(WorkerKvClient).GetField("_timeout", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(client, TimeSpan.FromMilliseconds(50));

        var act = () => client.GetEntryAsync("k");

        var ex = (await act.Should().ThrowAsync<MilvaionKvException>()).Which;
        ex.Message.Should().Contain("did not answer");
        ex.InnerException.Should().BeAssignableTo<OperationCanceledException>();
    }

    [Fact]
    public async Task CancelledByTheCaller_ShouldStayACancellation()
    {
        var handler = new FakeHandler(_ => throw new InvalidOperationException()) { Delay = true };
        var client = WorkerKvClient.Create("http://api:5000", "k", handler);
        using var cts = new CancellationTokenSource();

        var task = client.GetEntryAsync("k", cancellationToken: cts.Token);
        await cts.CancelAsync();

        await task.Invoking(t => t).Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task EveryCall_ShouldMakeExactlyOneRequest_NoRetries()
    {
        var (client, handler) = NewClient(_ => Json(HttpStatusCode.ServiceUnavailable, Error("busy")));

        await client.Invoking(c => c.GetEntryAsync("k")).Should().ThrowAsync<MilvaionKvException>();
        await client.Invoking(c => c.SetAsync("k", 1)).Should().ThrowAsync<MilvaionKvException>();

        handler.Requests.Should().HaveCount(2);
    }

    #endregion

    #region Setup

    [Fact]
    public void For_ShouldBeNullWithoutAddressOrKey_AndShareOneClientPerAddressAndKey()
    {
        WorkerKvClient.For(new WorkerOptions()).Should().BeNull();
        WorkerKvClient.For(null).Should().BeNull();
        WorkerKvClient.For(new WorkerOptions { Kv = new WorkerKvSettings { ApiBaseUrl = "ftp://x", ApiKey = "k" } }).Should().BeNull();
        WorkerKvClient.For(new WorkerOptions { Kv = new WorkerKvSettings { ApiBaseUrl = "https://x" } }).Should().BeNull();

        var options = new WorkerOptions { Kv = new WorkerKvSettings { ApiBaseUrl = "http://kv-test-host-1:5000", ApiKey = "kv-test-key" } };

        var first = WorkerKvClient.For(options);

        first.Should().NotBeNull();
        WorkerKvClient.For(options).Should().BeSameAs(first);
        WorkerKvClient.For(new WorkerOptions { Kv = new WorkerKvSettings { ApiBaseUrl = "http://kv-test-host-1:5000", ApiKey = "other-key" } }).Should().NotBeSameAs(first);
    }

    [Fact]
    public void Settings_ShouldFallBackToTheFileSettingsAndTheTransport()
    {
        var options = new WorkerOptions { Http = new() { BaseUrl = "https://api.example.com/", ApiKey = "k1" } };

        options.Kv.Resolve(options).Should().Be(("https://api.example.com", "k1"));

        options.Kv = new WorkerKvSettings { ApiBaseUrl = " http://kv:5000 ", ApiKey = " k2 " };
        options.Kv.Resolve(options).Should().Be(("http://kv:5000", "k2"));
    }

    [Fact]
    public async Task Unavailable_ShouldExplainWhatToConfigure_OnEveryCall()
    {
        var kv = new JobContext(Guid.NewGuid(), null, "w", null, null, null, CancellationToken.None).Kv;

        kv.Should().BeSameAs(UnavailableJobKv.Instance);

        foreach (var call in new Func<Task>[]
        {
            () => kv.GetAsync<int>("k"),
            () => kv.GetEntryAsync("k"),
            () => kv.SetAsync("k", 1),
            () => kv.IncrementAsync("k"),
            () => kv.DeleteAsync("k"),
        })
        {
            (await call.Should().ThrowAsync<MilvaionKvException>()).Which.Message.Should().Contain("Worker:Kv:ApiBaseUrl");
        }
    }

    #endregion

    private sealed record Person(string Name, int Age);

    private sealed record Recorded(string Method, string Path, string Query, string ApiKey, string Body);

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Recorded> Requests { get; } = [];

        public bool Delay { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);

            Requests.Add(new Recorded(request.Method.Method, request.RequestUri!.AbsolutePath, request.RequestUri.Query, request.Headers.TryGetValues("X-ApiKey", out var values) ? values.Single() : null, body));

            if (Delay)
                await Task.Delay(Timeout.Infinite, cancellationToken);

            return respond(request);
        }
    }
}
