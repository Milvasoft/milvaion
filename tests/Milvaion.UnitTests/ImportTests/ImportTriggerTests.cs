using FluentAssertions;
using Milvaion.Application.Importing;
using Milvaion.Domain.Enums;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ImportTests;

/// <summary>
/// How the triggers of Kestra flows and n8n workflows map to event triggers.
/// </summary>
[Trait("Application Unit Tests", "Import event triggers.")]
public class ImportTriggerTests
{
    private static ImportPlan Plan(ImportSource source, string content, string name = "f.yml")
        => ImportPlanner.Plan(source, [new ImportFile { Name = name, Content = content }], new ImportOptions(), ImportFixtures.Environment());

    private static ImportWorkflowSpec Kestra(string triggers)
    {
        var plan = Plan(ImportSource.Kestra, $"""
            id: orders
            namespace: company.shop
            tasks:
              - id: hello
                type: io.kestra.plugin.core.log.Log
                message: hi
            triggers:
            {triggers}
            """);

        return plan.Items.Single(i => i.Workflow != null).Workflow;
    }

    private static ImportPlanItem KestraItem(string triggers)
        => Plan(ImportSource.Kestra, $"""
            id: orders
            namespace: company.shop
            tasks:
              - id: hello
                type: io.kestra.plugin.core.log.Log
                message: hi
            triggers:
            {triggers}
            """).Items.Single(i => i.Workflow != null);

    #region Kestra

    [Fact]
    public void Kestra_FlowTrigger_WatchesTheSourceWorkflow()
    {
        var plan = Plan(ImportSource.Kestra, """
            id: close-day
            namespace: company.shop
            tasks:
              - id: hello
                type: io.kestra.plugin.core.log.Log
                message: hi
            ---
            id: report
            namespace: company.shop
            tasks:
              - id: hello
                type: io.kestra.plugin.core.log.Log
                message: hi
            triggers:
              - id: after_close
                type: io.kestra.plugin.core.trigger.Flow
                inputs:
                  run: "{{ trigger.executionId }}"
                conditions:
                  - type: io.kestra.plugin.core.condition.ExecutionFlowCondition
                    namespace: company.shop
                    flowId: close-day
                  - type: io.kestra.plugin.core.condition.ExecutionStatusCondition
                    in: [SUCCESS, WARNING]
            """);

        var item = plan.Items.Single(i => i.Workflow?.Triggers.Count > 0);
        var trigger = item.Workflow.Triggers.Should().ContainSingle().Subject;

        trigger.Kind.Should().Be(WorkflowTriggerKind.Flow);
        trigger.Name.Should().Be("after-close");
        trigger.SourceWorkflowRef.Should().Be("company.shop.close-day");
        trigger.Config["states"]!.AsArray().Select(s => s.GetValue<string>()).Should().Equal("success", "partial");
        trigger.Config["inputTemplate"]!["run"]!.GetValue<string>().Should().Be("{{ input.runId }}");
        trigger.NeedsAttention.Should().BeFalse();
        ImportTriggers.Check(trigger).Should().BeEmpty();
        item.Notes.Should().NotContain(n => n.Message.Contains("no such trigger"));
        item.Summary.Should().Contain("1 event trigger(s)");
    }

    [Fact]
    public void Kestra_FlowTrigger_OnItself_IsNotImported()
    {
        var item = KestraItem("""
              - id: again
                type: io.kestra.plugin.core.trigger.Flow
                conditions:
                  - type: io.kestra.plugin.core.condition.ExecutionFlowCondition
                    namespace: company.shop
                    flowId: orders
            """);

        item.Workflow.Triggers.Should().BeEmpty();
        item.Notes.Should().Contain(n => n.Message.Contains("cannot start itself"));
    }

    [Fact]
    public void Kestra_HttpTrigger_BecomesAPollingTrigger()
    {
        var item = KestraItem("""
              - id: check_api
                type: io.kestra.plugin.core.http.Trigger
                uri: https://api.example.com/status
                method: POST
                body: "{}"
                interval: PT30S
                responseCondition: "{{ response.statusCode == 200 }}"
                headers:
                  X-Api-Key: "{{ secret('API_KEY') }}"
                  Accept: application/json
            """);

        var trigger = item.Workflow.Triggers.Should().ContainSingle().Subject;

        trigger.Kind.Should().Be(WorkflowTriggerKind.Polling);
        trigger.Config["source"]!.GetValue<string>().Should().Be("http");
        trigger.Config["intervalSeconds"]!.GetValue<int>().Should().Be(30);
        trigger.Config["condition"]!.GetValue<string>().Should().Be("{{ input.response.status == 200 }}");
        trigger.Config["http"]!["url"]!.GetValue<string>().Should().Be("https://api.example.com/status");
        trigger.Config["http"]!["method"]!.GetValue<string>().Should().Be("POST");
        trigger.Config["http"]!["headers"]!["Accept"]!.GetValue<string>().Should().Be("application/json");
        trigger.Config["http"]!["secretHeaders"]!["X-Api-Key"]!.GetValue<string>().Should().NotContain("{{");
        ImportTriggers.Check(trigger).Should().BeEmpty();

        // The secret is not in the project yet.
        trigger.NeedsAttention.Should().BeTrue();
        item.Notes.Should().Contain(n => n.Level == ImportNoteLevel.Attention && n.Message.Contains("Create the secret"));
    }

    [Fact]
    public void Kestra_JdbcTrigger_PollsAQueryJob()
    {
        var workflow = Kestra("""
              - id: new_orders
                type: io.kestra.plugin.jdbc.postgresql.Trigger
                url: jdbc:postgresql://db.internal:5432/shop
                username: reader
                sql: SELECT id FROM orders WHERE processed = false
                interval: PT5M
            """);

        var trigger = workflow.Triggers.Should().ContainSingle().Subject;

        trigger.Kind.Should().Be(WorkflowTriggerKind.Polling);
        trigger.Config["source"]!.GetValue<string>().Should().Be("job");
        trigger.Config["intervalSeconds"]!.GetValue<int>().Should().Be(300);
        trigger.JobRef.Should().NotBeNull();

        var job = workflow.Jobs.Single(j => j.Ref == trigger.JobRef);

        job.JobData["query"]!.GetValue<string>().Should().Contain("FROM orders");
        job.JobData["queryType"]!.GetValue<string>().Should().Be("Reader");
        job.StepOnly.Should().BeTrue();
        ImportTriggers.Check(trigger).Should().BeEmpty();
    }

    [Fact]
    public void Kestra_KafkaRealtimeTrigger_BecomesAQueueTrigger()
    {
        var workflow = Kestra("""
              - id: orders_topic
                type: io.kestra.plugin.kafka.RealtimeTrigger
                topic: orders
                groupId: milvaion
                properties:
                  bootstrap.servers: kafka-1:9092,kafka-2:9092
            """);

        var trigger = workflow.Triggers.Should().ContainSingle().Subject;

        trigger.Kind.Should().Be(WorkflowTriggerKind.Queue);
        trigger.Config["broker"]!.GetValue<string>().Should().Be("kafka");
        trigger.Config["queue"]!.GetValue<string>().Should().Be("orders");
        trigger.Config["bootstrapServers"]!.GetValue<string>().Should().Be("kafka-1:9092,kafka-2:9092");
        trigger.Config["mode"]!.GetValue<string>().Should().Be("perMessage");
        trigger.NeedsAttention.Should().BeFalse();
        ImportTriggers.Check(trigger).Should().BeEmpty();
    }

    [Fact]
    public void Kestra_AmqpTrigger_KeepsThePasswordInASecret()
    {
        var plan = Plan(ImportSource.Kestra, """
            id: orders
            namespace: company.shop
            tasks:
              - id: hello
                type: io.kestra.plugin.core.log.Log
                message: hi
            triggers:
              - id: queue
                type: io.kestra.plugin.amqp.Trigger
                url: amqp://app:not-a-real-password@rabbit:5672/shop
                queue: orders
                maxRecords: 20
            """);

        var trigger = plan.Items.Single(i => i.Workflow != null).Workflow.Triggers.Single();

        trigger.Config["broker"]!.GetValue<string>().Should().Be("rabbitmq");
        trigger.Config["mode"]!.GetValue<string>().Should().Be("batch");
        trigger.Config["batchSize"]!.GetValue<int>().Should().Be(20);
        trigger.Config.ToJsonString().Should().NotContain("not-a-real-password");
        plan.Secrets.Should().Contain(s => s.Name == trigger.Config["connectionSecret"]!.GetValue<string>());
        ImportTriggers.Check(trigger).Should().BeEmpty();
    }

    [Fact]
    public void Kestra_SftpTrigger_BecomesAFileTrigger()
    {
        var workflow = Kestra("""
              - id: incoming
                type: io.kestra.plugin.fs.sftp.Trigger
                host: sftp.example.com
                username: drop
                password: "{{ secret('SFTP_PASSWORD') }}"
                from: /in
                regExp: ".*\\.csv$"
                action: MOVE
                moveDirectory: /done
                interval: PT1M
            """);

        var trigger = workflow.Triggers.Should().ContainSingle().Subject;

        trigger.Kind.Should().Be(WorkflowTriggerKind.File);
        trigger.Config["protocol"]!.GetValue<string>().Should().Be("sftp");
        trigger.Config["path"]!.GetValue<string>().Should().Be("/in");
        trigger.Config["pattern"]!.GetValue<string>().Should().Be("*.csv");
        trigger.Config["afterProcessing"]!.GetValue<string>().Should().Be("move");
        trigger.Config["moveTo"]!.GetValue<string>().Should().Be("/done");
        trigger.Config["passwordSecret"]!.GetValue<string>().Should().Contain("sftp").And.NotContain("{{");
        ImportTriggers.Check(trigger).Should().BeEmpty();
    }

    [Fact]
    public void Kestra_S3Trigger_WithARegexThatIsNotAPattern_NeedsAttention()
    {
        var item = KestraItem("""
              - id: bucket
                type: io.kestra.plugin.aws.s3.Trigger
                bucket: reports
                prefix: daily/
                region: eu-central-1
                accessKeyId: AKIAEXAMPLE
                secretKeyId: "{{ secret('AWS_SECRET') }}"
                regExp: "^(a|b)\\.csv$"
                action: DELETE
            """);

        var trigger = item.Workflow.Triggers.Should().ContainSingle().Subject;

        trigger.Config["protocol"]!.GetValue<string>().Should().Be("s3");
        trigger.Config["afterProcessing"]!.GetValue<string>().Should().Be("delete");
        trigger.Config["pattern"]!.GetValue<string>().Should().Be("**/*");
        trigger.NeedsAttention.Should().BeTrue();
        item.Notes.Should().Contain(n => n.Message.Contains("regular expression"));
        ImportTriggers.Check(trigger).Should().BeEmpty();
    }

    [Theory]
    [InlineData("io.kestra.plugin.nats.Trigger", "do not support yet")]
    [InlineData("io.kestra.plugin.mqtt.RealtimeTrigger", "do not support yet")]
    [InlineData("io.kestra.plugin.mongodb.Trigger", "no MongoDB probe")]
    public void Kestra_TriggersWithoutAnEquivalent_LeaveANote(string type, string note)
    {
        var item = KestraItem($"""
              - id: other
                type: {type}
            """);

        item.Workflow.Triggers.Should().BeEmpty();
        item.Notes.Should().Contain(n => n.Level == ImportNoteLevel.Attention && n.Message.Contains(note));
    }

    #endregion

    #region n8n

    private static ImportPlanItem N8n(string type, string parameters, string credentials)
        => Plan(ImportSource.N8n, $$"""
            {
              "id": "w1",
              "name": "Inbox",
              "nodes": [
                { "id": "1", "name": "Trigger", "type": "{{type}}", "typeVersion": 1, "position": [0, 0], "parameters": {{parameters}}, "credentials": {{credentials}} },
                { "id": "2", "name": "Wait", "type": "n8n-nodes-base.noOp", "typeVersion": 1, "position": [200, 0], "parameters": {} }
              ],
              "connections": { "Trigger": { "main": [[{ "node": "Wait", "type": "main", "index": 0 }]] } }
            }
            """, "w.json").Items.Single(i => i.Workflow != null);

    [Fact]
    public void N8n_EmailReadImap_BecomesAMailTrigger()
    {
        var item = N8n("n8n-nodes-base.emailReadImap", """{ "mailbox": "Orders", "postProcessAction": "read" }""", """{ "imap": { "id": "5", "name": "Shop mail" } }""");
        var trigger = item.Workflow.Triggers.Should().ContainSingle().Subject;

        trigger.Kind.Should().Be(WorkflowTriggerKind.Email);
        trigger.Config["folder"]!.GetValue<string>().Should().Be("Orders");
        trigger.Config["afterProcessing"]!.GetValue<string>().Should().Be("markRead");
        trigger.Config["passwordSecret"]!.GetValue<string>().Should().Be("n8n-shop-mail-password");
        trigger.NeedsAttention.Should().BeTrue();
        item.Workflow.Steps.Should().NotContain(s => s.Name == "Trigger");
        ImportTriggers.Check(trigger).Should().BeEmpty();
    }

    [Theory]
    [InlineData("n8n-nodes-base.rabbitmqTrigger", """{ "queue": "orders" }""", "rabbitmq")]
    [InlineData("n8n-nodes-base.kafkaTrigger", """{ "topic": "orders", "groupId": "g" }""", "kafka")]
    [InlineData("n8n-nodes-base.awsSqsTrigger", """{ "queue": "https://sqs.eu-central-1.amazonaws.com/1/orders" }""", "sqs")]
    public void N8n_QueueTriggers_BecomeQueueTriggers(string type, string parameters, string broker)
    {
        var item = N8n(type, parameters, """{ "cred": { "id": "1", "name": "Broker" } }""");
        var trigger = item.Workflow.Triggers.Should().ContainSingle().Subject;

        trigger.Kind.Should().Be(WorkflowTriggerKind.Queue);
        trigger.Config["broker"]!.GetValue<string>().Should().Be(broker);
        trigger.NeedsAttention.Should().BeTrue();
        ImportTriggers.Check(trigger).Should().BeEmpty();
    }

    #endregion

    #region Helpers

    [Theory]
    [InlineData(".*\\.csv$", "*.csv")]
    [InlineData("^report-.*\\.json$", "report-*.json")]
    [InlineData(".*/in/.*\\.txt", "in/*.txt")]
    [InlineData("data_..\\.csv", "data_??.csv")]
    [InlineData(null, "*")]
    [InlineData("(a|b)\\.csv", null)]
    [InlineData("[0-9]+\\.csv", null)]
    public void GlobOf_TurnsSimpleRegexesIntoPatterns(string regex, string glob) => ImportTriggers.GlobOf(regex).Should().Be(glob);

    [Theory]
    [InlineData("PT30S", 30)]
    [InlineData("PT5M", 300)]
    [InlineData("P1D", 86400)]
    [InlineData("90s", 90)]
    [InlineData("nonsense", null)]
    public void Seconds_ReadsDurations(string duration, int? seconds) => ImportTriggers.Seconds(duration).Should().Be(seconds);

    [Fact]
    public void SecretName_ReadsOnlyAWholeReference()
    {
        ImportTriggers.SecretName("{{secret:kestra-api}}").Should().Be("kestra-api");
        ImportTriggers.SecretName("Bearer {{secret:kestra-api}}").Should().BeNull();
    }

    [Fact]
    public void Summary_CountsWebhooksAndEventTriggers()
        => ImportTriggers.Summary([new ImportTriggerSpec(), new ImportTriggerSpec { Kind = WorkflowTriggerKind.Queue, Config = new JsonObject() }])
                         .Should().Be(", 1 webhook trigger(s), 1 event trigger(s)");

    #endregion
}
