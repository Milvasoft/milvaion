using FluentAssertions;
using MessagingWorker.Jobs;
using MessagingWorker.Options;
using MessagingWorker.Services;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using Milvasoft.Milvaion.Sdk.Worker.Utils;
using System.Text.Json;

namespace Milvaion.UnitTests.MessagingWorkerTests;

[Trait("Worker Unit Tests", "MessagingWorker: connection resolution, options and consume limits.")]
public class MessagingConnectionAndOptionsTests
{
    private sealed class ManualTime : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Advance(TimeSpan by) => _ticks += by.Ticks;
    }

    private static Dictionary<string, KafkaConnection> Configured() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["Main"] = new KafkaConnection { BootstrapServers = "kafka:9092", Username = "svc", Password = "config-secret", Properties = new() { ["compression.type"] = "lz4" } },
        ["Other"] = new KafkaConnection { BootstrapServers = "other:9092" }
    };

    [Fact]
    public void Resolve_ShouldReturnTheNamedConnection_CaseInsensitively()
    {
        var connection = ConnectionResolver.Resolve("Kafka", Configured(), "main", null, allowInline: true);

        connection.BootstrapServers.Should().Be("kafka:9092");
        connection.Password.Should().Be("config-secret");
    }

    [Fact]
    public void Resolve_ShouldLayInlineFieldsOverTheNamedConnection()
    {
        var inline = new KafkaConnection { Password = "from-secret", ClientId = " ", BootstrapServers = "KAFKA:9092 " };

        var connection = ConnectionResolver.Resolve("Kafka", Configured(), "Main", inline, allowInline: true);

        connection.BootstrapServers.Should().Be("KAFKA:9092 ", "repeating the same endpoint is allowed");
        connection.Username.Should().Be("svc");
        connection.Password.Should().Be("from-secret");
        connection.ClientId.Should().BeNull("blank inline fields keep the named value");
        connection.Properties.Should().Contain("compression.type", "lz4");
    }

    [Theory]
    [InlineData("evil:9092", null, null)]
    [InlineData(null, "Plaintext", null)]
    [InlineData(null, null, "bootstrap.servers")]
    public void Resolve_ShouldNotLetInlineFieldsMoveANamedConnectionsCredentials(string servers, string protocol, string property)
    {
        var inline = new KafkaConnection
        {
            BootstrapServers = servers,
            SecurityProtocol = protocol,
            Properties = property == null ? null : new() { [property] = "evil:9092" }
        };

        var act = () => ConnectionResolver.Resolve("Kafka", Configured(), "Main", inline, allowInline: true);

        act.Should().Throw<PermanentJobException>().WithMessage("*cannot change where the Kafka connection 'Main' points*");
    }

    [Fact]
    public void Resolve_ShouldGuardEndpointsOfEveryTransport()
    {
        ConnectionResolver.ChangedEndpoint(new RabbitMqConnection { Host = "mq", UseTls = true }, new RabbitMqConnection { UseTls = false }).Should().Be("UseTls");
        ConnectionResolver.ChangedEndpoint(new MqttConnection { Host = "mqtt" }, new MqttConnection { Port = 1884 }).Should().Be("Port");
        ConnectionResolver.ChangedEndpoint(new AwsConnection { Region = "eu-west-1" }, new AwsConnection { Region = "us-east-1", AccessKeyId = "x" }).Should().BeNull();
        ConnectionResolver.ChangedEndpoint(new AzureMessagingConnection { FullyQualifiedNamespace = "a.servicebus.windows.net" }, new AzureMessagingConnection { FullyQualifiedNamespace = "b.servicebus.windows.net" }).Should().Be("FullyQualifiedNamespace");
        ConnectionResolver.ChangedEndpoint(new NatsConnectionSettings { Url = "nats://a" }, new NatsConnectionSettings { Token = "t" }).Should().BeNull();
    }

    [Fact]
    public void Merge_ShouldCombineDictionaries_TheOverrideWinning()
    {
        var merged = ConnectionResolver.Merge(new KafkaConnection { Properties = new() { ["a"] = "1", ["b"] = "1" } }, new KafkaConnection { Properties = new() { ["b"] = "2", ["c"] = "3" } });

        merged.Properties.Should().BeEquivalentTo(new Dictionary<string, string> { ["a"] = "1", ["b"] = "2", ["c"] = "3" });
    }

    [Fact]
    public void Resolve_ShouldNotChangeTheConfiguredConnection()
    {
        var configured = Configured();

        var connection = ConnectionResolver.Resolve("Kafka", configured, "Main", new KafkaConnection { Password = "p" }, allowInline: true);
        connection.Properties["z"] = "w";

        configured["Main"].Properties.Should().HaveCount(1);
    }

    [Fact]
    public void Resolve_ShouldUseInlineFieldsAlone_WhenNoNameIsGiven()
    {
        var connection = ConnectionResolver.Resolve("Kafka", Configured(), null, new KafkaConnection { BootstrapServers = "inline:9092" }, allowInline: true);

        connection.BootstrapServers.Should().Be("inline:9092");
    }

    [Fact]
    public void Resolve_ShouldDefaultToTheOnlyConfiguredConnection()
    {
        var single = new Dictionary<string, KafkaConnection> { ["Only"] = new() { BootstrapServers = "only:9092" } };

        ConnectionResolver.Resolve("Kafka", single, null, new KafkaConnection(), allowInline: false).BootstrapServers.Should().Be("only:9092");
    }

    [Fact]
    public void Resolve_ShouldRefuseUnknownNames_AndListTheConfiguredOnes()
    {
        var act = () => ConnectionResolver.Resolve("Kafka", Configured(), "missing", null, allowInline: true);

        act.Should().Throw<PermanentJobException>().WithMessage("*'missing'*Main, Other*");
    }

    [Fact]
    public void Resolve_ShouldRefuseInlineFields_WhenTheWorkerDoesNotAllowThem()
    {
        var act = () => ConnectionResolver.Resolve("Kafka", Configured(), "Main", new KafkaConnection { BootstrapServers = "evil:9092" }, allowInline: false);

        act.Should().Throw<PermanentJobException>().WithMessage("*AllowInlineConnections*");
    }

    [Fact]
    public void Resolve_ShouldRefuse_WhenThereIsNoConnectionAtAll()
    {
        var act = () => ConnectionResolver.Resolve("Kafka", Configured(), null, null, allowInline: true);

        act.Should().Throw<PermanentJobException>().WithMessage("No Kafka connection*");
    }

    [Fact]
    public void Options_Defaults_ShouldBeValid() => new MessagingWorkerOptions().Validate().Should().BeEmpty();

    [Fact]
    public void Options_ShouldReportBadLimitsAndIncompleteConnections()
    {
        var options = new MessagingWorkerOptions
        {
            MaxMessagesPerJob = 0,
            MaxConsumeWaitSeconds = 0,
            Kafka = new() { ["k"] = new KafkaConnection() },
            RabbitMQ = new() { ["r"] = new RabbitMqConnection { Port = 5672 } },
            Sqs = new() { ["s"] = new AwsConnection() },
            PubSub = new() { ["p"] = new GcpConnection() },
            ServiceBus = new() { ["sb"] = new AzureMessagingConnection { TenantId = "t" } },
            Nats = new() { ["n"] = new NatsConnectionSettings() },
            Mqtt = new() { ["m"] = new MqttConnection { Host = "h", Port = 70000 } },
            Redis = new() { ["rd"] = null }
        };

        var errors = options.Validate();

        errors.Should().Contain(e => e.Contains("MaxMessagesPerJob"));
        errors.Should().Contain(e => e.Contains("MaxConsumeWaitSeconds"));
        errors.Should().Contain(e => e.Contains("Kafka:k") && e.Contains("BootstrapServers"));
        errors.Should().Contain(e => e.Contains("RabbitMQ:r"));
        errors.Should().Contain(e => e.Contains("Sqs:s"));
        errors.Should().Contain(e => e.Contains("PubSub:p"));
        errors.Should().Contain(e => e.Contains("ServiceBus:sb"));
        errors.Should().Contain(e => e.Contains("Nats:n"));
        errors.Should().Contain(e => e.Contains("Mqtt:m") && e.Contains("Port"));
        errors.Should().Contain(e => e.Contains("Redis:rd") && e.Contains("empty"));
    }

    [Theory]
    [InlineData(typeof(KafkaPublishJobData), "Topic")]
    [InlineData(typeof(KafkaConsumeBatchJobData), "GroupId")]
    [InlineData(typeof(RabbitMqPublishJobData), "RoutingKey")]
    [InlineData(typeof(RabbitMqConsumeBatchJobData), "Queue")]
    [InlineData(typeof(SqsPublishJobData), "Queue")]
    [InlineData(typeof(SqsConsumeBatchJobData), "DeleteAfterRead")]
    [InlineData(typeof(PubSubPublishJobData), "Topic")]
    [InlineData(typeof(ServiceBusPublishJobData), "EntityPath")]
    [InlineData(typeof(ServiceBusConsumeBatchJobData), "SubscriptionName")]
    [InlineData(typeof(EventHubsPublishJobData), "EventHubName")]
    [InlineData(typeof(NatsPublishJobData), "JetStream")]
    [InlineData(typeof(MqttPublishJobData), "Qos")]
    [InlineData(typeof(RedisStreamAddJobData), "BodyField")]
    public void JobData_ShouldProduceAFormSchema(Type jobDataType, string property)
    {
        var schema = JobDataTypeHelper.GenerateSchemaJson(jobDataType);

        schema.Should().Contain($"\"{JsonNamingPolicy.CamelCase.ConvertName(property)}\"").And.Contain("\"connectionName\"");
    }

    [Fact]
    public void ConsumeBudget_ShouldCapTheJobsLimitsByTheWorkers()
    {
        var budget = ConsumeBudget.For(new KafkaConsumeBatchJobData { MaxMessages = 1000, MaxWaitSeconds = 600 }, new MessagingWorkerOptions { MaxConsumeMessages = 50, MaxConsumeWaitSeconds = 60 });

        budget.MaxMessages.Should().Be(50);
        budget.MaxWait.Should().Be(TimeSpan.FromSeconds(60));
    }

    [Fact]
    public void ConsumeBudget_ShouldRefuseNonPositiveLimits()
    {
        var act = () => ConsumeBudget.For(new SqsConsumeBatchJobData { MaxMessages = 0 }, new MessagingWorkerOptions());

        act.Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void ConsumeBudget_ShouldStopAtMaxMessages()
    {
        var budget = new ConsumeBudget(2, TimeSpan.FromMinutes(1), TimeSpan.Zero, 1000, new ManualTime());

        budget.TryAccept(1).Should().BeTrue();
        budget.StopReason().Should().BeNull();
        budget.TryAccept(1).Should().BeTrue();
        budget.TryAccept(1).Should().BeFalse();
        budget.StopReason().Should().Be("MaxMessages");
    }

    [Fact]
    public void ConsumeBudget_ShouldAlwaysTakeTheFirstMessage_AndTruncateAfterTheSizeLimit()
    {
        var budget = new ConsumeBudget(10, TimeSpan.FromMinutes(1), TimeSpan.Zero, 100, new ManualTime());

        budget.TryAccept(150).Should().BeTrue();
        budget.TryAccept(1).Should().BeFalse();
        budget.Truncated.Should().BeTrue();
        budget.StopReason().Should().Be("ResultSize");
    }

    [Fact]
    public void ConsumeBudget_ShouldStopWhenIdle_OrWhenTheWaitIsOver()
    {
        var time = new ManualTime();
        var budget = new ConsumeBudget(10, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(5), 1000, time);

        budget.NextWait(TimeSpan.FromSeconds(20)).Should().Be(TimeSpan.FromSeconds(5));

        time.Advance(TimeSpan.FromSeconds(5));
        budget.StopReason().Should().Be("Empty");

        var busy = new ConsumeBudget(10, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(5), 1000, time);

        time.Advance(TimeSpan.FromSeconds(4));
        busy.TryAccept(1);
        time.Advance(TimeSpan.FromSeconds(4));
        busy.StopReason().Should().BeNull("a message arrived within the idle time");
        time.Advance(TimeSpan.FromSeconds(1));
        busy.StopReason().Should().Be("Idle");

        var joining = new ConsumeBudget(10, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(5), 1000, time) { IdlePaused = true };

        time.Advance(TimeSpan.FromSeconds(10));
        joining.StopReason().Should().BeNull("the idle time does not count while paused");
        joining.IdlePaused = false;
        time.Advance(TimeSpan.FromSeconds(4));
        joining.StopReason().Should().BeNull("the idle time starts when the pause ends");
        time.Advance(TimeSpan.FromSeconds(1));
        joining.StopReason().Should().Be("Empty");

        var patient = new ConsumeBudget(10, TimeSpan.FromSeconds(30), TimeSpan.Zero, 1000, time);

        patient.TryAccept(1);
        time.Advance(TimeSpan.FromSeconds(30));
        patient.StopReason().Should().Be("MaxWait");
        patient.NextWait(TimeSpan.FromSeconds(20)).Should().Be(TimeSpan.Zero);
    }
}
