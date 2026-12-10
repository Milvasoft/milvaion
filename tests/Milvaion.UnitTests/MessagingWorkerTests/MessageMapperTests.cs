using FluentAssertions;
using MessagingWorker.Jobs;
using MessagingWorker.Options;
using MessagingWorker.Services;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Text;
using System.Text.Json;

namespace Milvaion.UnitTests.MessagingWorkerTests;

[Trait("Worker Unit Tests", "MessagingWorker: message mapping, bodies and headers.")]
public class MessageMapperTests
{
    private static readonly JsonSerializerOptions _jobDataJson = new() { PropertyNameCaseInsensitive = true };

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static MessagingWorkerOptions Options() => new();

    [Fact]
    public void Collect_ShouldUseMessagesList_WhenGiven()
    {
        var data = new KafkaPublishJobData
        {
            Topic = "t",
            Body = "ignored",
            Messages = [new OutgoingMessage { Body = "a" }, new OutgoingMessage { Body = "b", Key = "k" }]
        };

        var messages = MessageMapper.Collect(data, Options());

        messages.Should().HaveCount(2);
        messages[1].Key.Should().Be("k");
    }

    [Fact]
    public void Collect_ShouldBuildSingleMessage_FromTopLevelFields()
    {
        var data = new SqsPublishJobData
        {
            Queue = "q",
            Body = "hello",
            Key = "group",
            Headers = new() { ["h"] = "v" },
            ContentType = "text/plain",
            MessageId = "id-1",
            CorrelationId = "corr"
        };

        var message = MessageMapper.Collect(data, Options()).Should().ContainSingle().Subject;

        message.Body.Should().Be("hello");
        message.Key.Should().Be("group");
        message.Headers.Should().ContainKey("h");
        message.ContentType.Should().Be("text/plain");
        message.MessageId.Should().Be("id-1");
        message.CorrelationId.Should().Be("corr");
    }

    [Fact]
    public void Collect_ShouldRefuse_WhenThereIsNothingToPublish()
    {
        var act = () => MessageMapper.Collect(new KafkaPublishJobData { Topic = "t" }, Options());

        act.Should().Throw<PermanentJobException>().WithMessage("*Nothing to publish*");
    }

    [Fact]
    public void Collect_ShouldRefuse_MoreMessagesThanTheWorkerAllows()
    {
        var data = new KafkaPublishJobData { Topic = "t", Messages = [.. Enumerable.Range(0, 3).Select(i => new OutgoingMessage { Body = i.ToString() })] };

        var act = () => MessageMapper.Collect(data, new MessagingWorkerOptions { MaxMessagesPerJob = 2 });

        act.Should().Throw<PermanentJobException>().WithMessage("*MaxMessagesPerJob*");
    }

    [Fact]
    public void Collect_ShouldRefuse_TooLargeMessages()
    {
        var data = new KafkaPublishJobData { Topic = "t", Body = new string('x', 11) };

        var act = () => MessageMapper.Collect(data, new MessagingWorkerOptions { MaxMessageBytes = 10 });

        act.Should().Throw<PermanentJobException>().WithMessage("*Message 0 is 11 bytes*");
    }

    [Fact]
    public void Collect_ShouldRefuse_HeadersWithoutName()
    {
        var data = new KafkaPublishJobData { Topic = "t", Messages = [new OutgoingMessage { Body = "a", Headers = new() { [" "] = "v" } }] };

        var act = () => MessageMapper.Collect(data, Options());

        act.Should().Throw<PermanentJobException>().WithMessage("*header without a name*");
    }

    [Fact]
    public void GetBody_ShouldEncodeTextAsUtf8()
        => MessageMapper.GetBody(new OutgoingMessage { Body = "çağ" }).Should().Equal(Encoding.UTF8.GetBytes("çağ"));

    [Fact]
    public void GetBody_ShouldDecodeBase64()
        => MessageMapper.GetBody(new OutgoingMessage { Body = Convert.ToBase64String([1, 2, 255]), BodyEncoding = MessageBodyEncoding.Base64 }).Should().Equal(1, 2, 255);

    [Fact]
    public void GetBody_ShouldRefuseInvalidBase64()
    {
        var act = () => MessageMapper.GetBody(new OutgoingMessage { Body = "not base64!", BodyEncoding = MessageBodyEncoding.Base64 }, 4);

        act.Should().Throw<PermanentJobException>().WithMessage("Message 4*");
    }

    [Fact]
    public void GetBody_ShouldSendJsonObjectsAsTheirJson()
        => Encoding.UTF8.GetString(MessageMapper.GetBody(new OutgoingMessage { Body = Json("{\"a\":1,\"b\":[true]}") })).Should().Be("{\"a\":1,\"b\":[true]}");

    [Fact]
    public void GetBody_ShouldSendJsonStringsAsText()
        => Encoding.UTF8.GetString(MessageMapper.GetBody(new OutgoingMessage { Body = Json("\"plain\"") })).Should().Be("plain");

    [Fact]
    public void GetBody_ShouldBeEmpty_ForNullBody()
    {
        MessageMapper.GetBody(new OutgoingMessage()).Should().BeEmpty();
        MessageMapper.GetBody(new OutgoingMessage { Body = Json("null") }).Should().BeEmpty();
    }

    [Fact]
    public void GetBodyText_ShouldKeepBase64AsText()
        => MessageMapper.GetBodyText(new OutgoingMessage { Body = "AQI=", BodyEncoding = MessageBodyEncoding.Base64 }).Should().Be("AQI=");

    [Fact]
    public void JobData_ShouldDeserializeFromTheDashboardJson()
    {
        const string json = """
        {
          "connectionName": "main",
          "topic": "orders",
          "acks": "Leader",
          "messages": [
            { "body": { "orderId": 42 }, "key": "42", "headers": { "source": "milvaion" } },
            { "body": "AAEC", "bodyEncoding": "Base64" }
          ]
        }
        """;

        var data = JsonSerializer.Deserialize<KafkaPublishJobData>(json, _jobDataJson);
        var messages = MessageMapper.Collect(data, Options());

        data.Acks.Should().Be(KafkaAcks.Leader);
        data.DeliveryTimeoutSeconds.Should().Be(30);
        Encoding.UTF8.GetString(MessageMapper.GetBody(messages[0])).Should().Be("{\"orderId\":42}");
        MessageMapper.ResolveContentType(messages[0]).Should().Be(MessageMapper.JsonContentType);
        MessageMapper.GetBody(messages[1], 1).Should().Equal(0, 1, 2);
    }

    [Fact]
    public void ResolveContentType_ShouldPreferTheMessagesOwn()
    {
        MessageMapper.ResolveContentType(new OutgoingMessage { Body = Json("{}"), ContentType = " application/vnd.x+json " }).Should().Be("application/vnd.x+json");
        MessageMapper.ResolveContentType(new OutgoingMessage { Body = Json("[1]") }).Should().Be("application/json");
        MessageMapper.ResolveContentType(new OutgoingMessage { Body = "text" }).Should().BeNull();
    }

    [Fact]
    public void BuildHeaders_ShouldPutUserHeadersFirst_AndAddFieldsOnlyWhenAsked()
    {
        var message = new OutgoingMessage
        {
            Body = Json("{}"),
            Headers = new() { ["x-tenant"] = "7", ["empty"] = null },
            MessageId = "m1",
            CorrelationId = "c1"
        };

        var all = MessageMapper.BuildHeaders(message, contentTypeAsHeader: true, idsAsHeaders: true);
        var none = MessageMapper.BuildHeaders(message, contentTypeAsHeader: false, idsAsHeaders: false);

        all.Select(h => h.Key).Should().Equal("x-tenant", "empty", "content-type", "message-id", "correlation-id");
        all.Should().Contain(new KeyValuePair<string, string>("content-type", "application/json"));
        all.Should().Contain(new KeyValuePair<string, string>("empty", ""));
        none.Select(h => h.Key).Should().Equal("x-tenant", "empty");
    }

    [Fact]
    public void BuildHeaders_ShouldNotReplaceAUserHeaderOfTheSameName()
    {
        var message = new OutgoingMessage { Body = "x", ContentType = "text/csv", Headers = new() { ["Content-Type"] = "mine" }, MessageId = "m" };

        var headers = MessageMapper.BuildHeaders(message, contentTypeAsHeader: true, idsAsHeaders: true);

        headers.Should().ContainSingle(h => h.Key.Equals("content-type", StringComparison.OrdinalIgnoreCase)).Which.Value.Should().Be("mine");
        headers.Should().Contain(new KeyValuePair<string, string>("message-id", "m"));
    }

    [Fact]
    public void ToByteHeaders_ShouldEncodeValuesAsUtf8()
    {
        var bytes = MessageMapper.ToByteHeaders([new("k", "ü")]);

        bytes.Should().ContainSingle().Which.Value.Should().Equal(Encoding.UTF8.GetBytes("ü"));
    }

    [Theory]
    [InlineData("content-type", null)]
    [InlineData("My.Attr_1", null)]
    [InlineData("AWS.trace", "cannot start with AWS.")]
    [InlineData("amazon.x", "cannot start with AWS.")]
    [InlineData("bad name", "not a valid")]
    [InlineData(".dot", "not a valid")]
    [InlineData("a..b", "not a valid")]
    public void ValidateSqsAttributes_ShouldApplySqsNameRules(string name, string expected)
    {
        var problem = MessageMapper.ValidateSqsAttributes([new(name, "v")]);

        if (expected == null)
            problem.Should().BeNull();
        else
            problem.Should().Contain(expected);
    }

    [Fact]
    public void ValidateSqsAttributes_ShouldRefuseMoreThanTenAndEmptyValues()
    {
        MessageMapper.ValidateSqsAttributes([.. Enumerable.Range(0, 11).Select(i => new KeyValuePair<string, string>($"a{i}", "v"))]).Should().Contain("at most 10");
        MessageMapper.ValidateSqsAttributes([new("a", "")]).Should().Contain("no value");
    }

    [Fact]
    public void ValidatePubSubAttributes_ShouldRefuseGoogPrefixAndLongValues()
    {
        MessageMapper.ValidatePubSubAttributes([new("googkey", "v")]).Should().Contain("goog");
        MessageMapper.ValidatePubSubAttributes([new("k", new string('v', 1025))]).Should().Contain("1024");
        MessageMapper.ValidatePubSubAttributes([new("k", "v")]).Should().BeNull();
    }

    [Fact]
    public void Batch_ShouldRespectCountAndSize_AndGiveOversizedItemsABatchOfTheirOwn()
    {
        var sizes = new[] { 4, 4, 4, 20, 1, 1, 1, 1 };

        var batches = MessageMapper.Batch(sizes, maxCount: 3, maxBytes: 10, s => s);

        batches.Select(b => b.ToArray()).Should().BeEquivalentTo(new[] { new[] { 4, 4 }, [4], [20], [1, 1, 1], [1] }, o => o.WithStrictOrdering());
    }

    [Fact]
    public void DecodeReceivedBody_ShouldReturnTextJsonOrBase64()
    {
        var json = Encoding.UTF8.GetBytes("{\"a\":1}");

        MessageMapper.DecodeReceivedBody(json, ConsumedBodyFormat.Text).Should().Be(("{\"a\":1}", "Text"));
        MessageMapper.DecodeReceivedBody(json, ConsumedBodyFormat.Base64).Should().Be((Convert.ToBase64String(json), "Base64"));

        var (body, encoding) = MessageMapper.DecodeReceivedBody(json, ConsumedBodyFormat.Json);

        encoding.Should().Be("Json");
        ((JsonElement)body).GetProperty("a").GetInt32().Should().Be(1);
    }

    [Fact]
    public void DecodeReceivedBody_ShouldFallBack_ForNonJsonAndNonUtf8()
    {
        MessageMapper.DecodeReceivedBody(Encoding.UTF8.GetBytes("not json"), ConsumedBodyFormat.Json).Should().Be(("not json", "Text"));
        MessageMapper.DecodeReceivedBody(new byte[] { 0xff, 0xfe }, ConsumedBodyFormat.Text).Should().Be(("//4=", "Base64"));
    }

    [Fact]
    public void HeaderText_ShouldDecodeUtf8_OrFallBackToBase64()
    {
        MessageMapper.HeaderText(Encoding.UTF8.GetBytes("v")).Should().Be("v");
        MessageMapper.HeaderText([0xff]).Should().Be("/w==");
        MessageMapper.HeaderText(null).Should().BeNull();
    }
}
