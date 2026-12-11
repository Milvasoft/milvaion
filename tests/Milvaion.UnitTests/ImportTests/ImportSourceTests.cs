using FluentAssertions;
using Milvaion.Application.Importing;
using Milvaion.Application.Importing.Sources;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ImportTests;

/// <summary>
/// The shapes each source can be exported in, and how their parts map.
/// </summary>
[Trait("Application Unit Tests", "Import sources.")]
public class ImportSourceTests
{
    private static ImportPlan Plan(ImportSource source, params (string Name, string Content)[] files)
        => ImportPlanner.Plan(source, [.. files.Select(f => new ImportFile { Name = f.Name, Content = f.Content })], new ImportOptions(), ImportFixtures.Environment());

    #region n8n

    [Fact]
    public void N8n_Expressions_AreTranslated()
    {
        var scope = new N8nScope("steps.fetch.result", false, new Dictionary<string, (string, bool)> { ["Fetch"] = ("steps.fetch.result", false), ["Hook"] = ("input", true) });

        Translate("={{ $json.total }}", scope).Should().Be("{{ steps.fetch.result.total }}");
        Translate("=Order {{ $json.id }}!", scope).Should().Be("Order {{ steps.fetch.result.id }}!");
        Translate("={{ $node[\"Fetch\"].json.items[0].sku }}", scope).Should().Be("{{ steps.fetch.result.items[0].sku }}");
        Translate("={{ $('Fetch').first().json.total > 10 && $json.ok === true }}", scope).Should().Be("{{ steps.fetch.result.total > 10 && steps.fetch.result.ok == true }}");
        Translate("={{ $('Hook').item.json.body.customer }}", scope).Should().Be("{{ input.customer }}");
        Translate("={{ $input.item.json.name }}", scope).Should().Be("{{ steps.fetch.result.name }}");
        Translate("={{ $now }}", scope).Should().Be("{{ now() }}");
        Translate("={{ $execution.id }}", scope).Should().Be("{{ run.id }}");
        Translate("plain text", scope).Should().Be("plain text");
    }

    [Theory]
    [InlineData("={{ $json.name.toUpperCase() }}", "methods")]
    [InlineData("={{ DateTime.now().toISO() }}", "JavaScript")]
    [InlineData("={{ $('Elsewhere').item.json.x }}", "does not run before")]
    [InlineData("={{ $('Hook').item.json.headers.authorization }}", "headers")]
    [InlineData("={{ items.map(i => i.json) }}", "JavaScript")]
    public void N8n_JavaScript_IsFlaggedNeverRun(string expression, string problem)
    {
        var scope = new N8nScope("steps.fetch.result", false, new Dictionary<string, (string, bool)> { ["Hook"] = ("input", true) });

        var (value, problems) = N8nExpressions.Translate(JsonValue.Create(expression), scope);

        problems.Should().ContainSingle().Which.Should().Contain(problem);
        value.Text().Should().StartWith("TODO n8n expression").And.NotContain("{{");
    }

    private static string Translate(string expression, N8nScope scope)
    {
        var (value, problems) = N8nExpressions.Translate(JsonValue.Create(expression), scope);

        problems.Should().BeEmpty();

        return value.Text();
    }

    [Fact]
    public void N8n_ErrorOutput_BecomesAnErrorEdge_AndDisabledNodesPassThrough()
    {
        var plan = Plan(ImportSource.N8n, ("w.json", """
            {
              "id": "w", "name": "W",
              "nodes": [
                { "id": "1", "name": "Start", "type": "n8n-nodes-base.manualTrigger", "typeVersion": 1, "position": [0,0], "parameters": {} },
                { "id": "2", "name": "Call", "type": "n8n-nodes-base.httpRequest", "typeVersion": 4.2, "position": [200,0], "parameters": { "url": "https://a.example.com" }, "onError": "continueErrorOutput" },
                { "id": "3", "name": "Ok", "type": "n8n-nodes-base.noOp", "typeVersion": 1, "position": [400,0], "parameters": {} },
                { "id": "4", "name": "Failed", "type": "n8n-nodes-base.noOp", "typeVersion": 1, "position": [400,200], "parameters": {}, "disabled": true }
              ],
              "connections": {
                "Start": { "main": [[{ "node": "Call", "type": "main", "index": 0 }]] },
                "Call": { "main": [[{ "node": "Ok", "type": "main", "index": 0 }], [{ "node": "Failed", "type": "main", "index": 0 }]] }
              }
            }
            """));

        var workflow = plan.Items.Single().Workflow;

        workflow.Edges.Should().Contain(new ImportEdgeSpec("call", "ok", null)).And.Contain(new ImportEdgeSpec("call", "failed", "error"));
        workflow.Steps.Single(s => s.Key == "failed").Notes.Should().Contain(n => n.Message.Contains("disabled"));
        plan.Items.Single().Status.Should().Be(ImportItemStatus.Converted);
        workflow.IsActive.Should().BeFalse("the n8n workflow was not active");
    }

    [Fact]
    public void N8n_SubWorkflowOutsideTheImport_IsAPlaceholder()
    {
        var plan = Plan(ImportSource.N8n, ("w.json", """
            {
              "id": "w", "name": "W", "active": true,
              "nodes": [
                { "id": "1", "name": "Start", "type": "n8n-nodes-base.manualTrigger", "typeVersion": 1, "position": [0,0], "parameters": {} },
                { "id": "2", "name": "Run other", "type": "n8n-nodes-base.executeWorkflow", "typeVersion": 1.2, "position": [200,0], "parameters": { "workflowId": { "__rl": true, "value": "elsewhere", "cachedResultName": "Elsewhere" } } }
              ],
              "connections": { "Start": { "main": [[{ "node": "Run other", "type": "main", "index": 0 }]] } }
            }
            """));

        var item = plan.Items.Single();
        var step = item.Workflow.Steps.Single();

        step.NodeType.Should().Be(WorkflowNodeType.Delay);
        step.Notes.Single().Message.Should().Contain("Elsewhere");
        item.Status.Should().Be(ImportItemStatus.NeedsAttention);
        item.Workflow.IsActive.Should().BeFalse();
    }

    [Fact]
    public void N8n_SubWorkflowImportedBefore_IsLinkedByItsId()
    {
        var environment = ImportFixtures.Environment();
        var earlier = Guid.CreateVersion7();
        environment.Imported.Add(new ImportedItemInfo("n8n", "Workflow", "child", earlier, "x", true));

        var plan = ImportPlanner.Plan(ImportSource.N8n, [new ImportFile { Name = "w.json", Content = """
            {
              "id": "w", "name": "W",
              "nodes": [
                { "id": "1", "name": "Start", "type": "n8n-nodes-base.manualTrigger", "typeVersion": 1, "position": [0,0], "parameters": {} },
                { "id": "2", "name": "Run child", "type": "n8n-nodes-base.executeWorkflow", "typeVersion": 1, "position": [200,0], "parameters": { "workflowId": "child" } }
              ],
              "connections": { "Start": { "main": [[{ "node": "Run child", "type": "main", "index": 0 }]] } }
            }
            """ }], new ImportOptions(), environment);

        plan.Items.Single().Workflow.Steps.Single().Config["workflowId"].Text().Should().Be(earlier.ToString());
    }

    [Fact]
    public void N8n_AgentWithoutAnAiConnection_AsksForOne()
    {
        var environment = ImportFixtures.Environment();
        environment.AiConnections.Clear();

        var plan = ImportPlanner.Plan(ImportSource.N8n, ImportFixtures.Files("n8n"), new ImportOptions(), environment);
        var agent = plan.Items.Single(i => i.OriginalId == "Wk1nOrderSync").Workflow.Steps.Single(s => s.NodeType == WorkflowNodeType.Agent);

        agent.Config["connection"].Text().Should().Be("n8n-openai");
        agent.Status.Should().Be(ImportItemStatus.NeedsAttention);
        agent.Notes.Should().Contain(n => n.Message.Contains("Create an AI connection"));
    }

    [Fact]
    public void N8n_ListOfWorkflows_InOneFile_IsRead()
    {
        var files = ImportFixtures.Files("n8n");
        var list = "[" + string.Join(",", files.Select(f => f.Content)) + "]";

        var plan = Plan(ImportSource.N8n, ("all.json", list));

        plan.Items.Select(i => i.OriginalId).Should().BeEquivalentTo(["Wk1nOrderSync", "Wk2nNotify01", "whatsapp-reminder"]);
    }

    [Fact]
    public void N8n_ServiceTriggerAndGmail_BecomeAWebhookTriggerAndAnEmailStep()
    {
        var workflow = ImportFixtures.Plan(ImportSource.N8n, "n8n").Items.Single(i => i.OriginalId == "whatsapp-reminder").Workflow;

        // The trigger is kept, so the condition after it can read what the service sent.
        workflow.Triggers.Should().ContainSingle(t => t.Name == "whatsapp-message-received");

        var condition = workflow.Steps.Single(s => s.Key == "is_reminder_message");

        condition.NodeType.Should().Be(WorkflowNodeType.Condition);
        condition.Config["expression"].Text().Should().Contain("input.entry[0].changes[0].value.messages[0].text.body");

        var mail = workflow.Steps.Single(s => s.Key == "send_reminder_email");
        var job = workflow.Jobs.Single(j => j.Ref == mail.JobRef);

        mail.NodeType.Should().Be(WorkflowNodeType.Task);
        job.JobName.Should().Be("SendEmailJob");
        job.JobData["configName"].Text().Should().Be("gmail");
        job.JobData["to"].AsArray().Select(a => a.Text()).Should().Equal("me@example.com");
        mail.Input["body"].Text().Should().Contain("messages[0].text.body");

        // An empty sticky note is not imported; one with text is.
        workflow.Notes.Should().ContainSingle().Which["text"].Text().Should().Contain("Reminder");
    }

    [Fact]
    public void N8n_NotAWorkflow_IsRefused()
    {
        var act = () => Plan(ImportSource.N8n, ("x.json", """{ "hello": "world" }"""));

        act.Should().Throw<ImportException>().WithMessage("*nodes*");
    }

    #endregion

    #region Kestra

    [Fact]
    public void Kestra_Dag_KeepsItsDependencies()
    {
        var plan = Plan(ImportSource.Kestra, ("f.yml", """
            id: dag
            namespace: n
            tasks:
              - id: graph
                type: io.kestra.plugin.core.flow.Dag
                tasks:
                  - task: { id: a, type: io.kestra.plugin.core.log.Log, message: a }
                  - task: { id: b, type: io.kestra.plugin.core.log.Log, message: b }
                    dependsOn: [a]
                  - task: { id: c, type: io.kestra.plugin.core.log.Log, message: c }
                    dependsOn: [a]
                  - task: { id: d, type: io.kestra.plugin.core.log.Log, message: d }
                    dependsOn: [b, c]
            """));

        plan.Items.Single().Workflow.Edges.Should().BeEquivalentTo(new[]
        {
            new ImportEdgeSpec("a", "b"), new ImportEdgeSpec("a", "c"), new ImportEdgeSpec("b", "d"), new ImportEdgeSpec("c", "d"),
        });
    }

    [Theory]
    [InlineData("{{ inputs.day }}", "{{ input.day }}")]
    [InlineData("{{ outputs.fetch.body.items }}", "{{ steps.fetch.result.items }}")]
    [InlineData("{{ outputs.q.rows }}", "{{ steps.q.result.data }}")]
    [InlineData("{{ outputs.q.size }}", "{{ steps.q.result.rowCount }}")]
    [InlineData("{{ execution.id }}", "{{ run.id }}")]
    [InlineData("{{ inputs.name | upper }}", "{{ upper(input.name) }}")]
    [InlineData("{{ inputs.name | default('x') }}", "{{ default(input.name, 'x') }}")]
    [InlineData("{{ inputs.a > 1 and inputs.b }}", "{{ input.a > 1 && input.b }}")]
    [InlineData("{{ vars.base }}/x", "https://b.example.com/x")]
    public void Kestra_Expressions_AreTranslated(string template, string expected)
    {
        var scope = new KestraScope(new Dictionary<string, (string, string)> { ["fetch"] = ("fetch", "http"), ["q"] = ("q", "sql") }, new Dictionary<string, string> { ["base"] = "https://b.example.com" }, "f", "n", false);
        var problems = new List<string>();

        KestraExpressions.Template(template, scope, new ImportSecrets("kestra"), "workflow:n.f", problems).Should().Be(expected);
        problems.Should().BeEmpty();
    }

    [Theory]
    [InlineData("{{ outputs.fetch.body | jq('.items') }}", "jq")]
    [InlineData("{{ trigger.date }}", "trigger")]
    [InlineData("{% for x in y %}{% endfor %}", "Pebble tags")]
    [InlineData("{{ outputs.missing.value }}", "not a task before")]
    public void Kestra_Unsupported_IsFlagged(string template, string problem)
    {
        var scope = new KestraScope(new Dictionary<string, (string, string)> { ["fetch"] = ("fetch", "http") }, new Dictionary<string, string>(), "f", "n", false);
        var problems = new List<string>();

        KestraExpressions.Template(template, scope, new ImportSecrets("kestra"), "workflow:n.f", problems).Should().StartWith("TODO Kestra expression");
        problems.Should().ContainSingle().Which.Should().Contain(problem);
    }

    [Fact]
    public void Kestra_SecretFunction_BecomesASecretReference()
    {
        var secrets = new ImportSecrets("kestra");
        var scope = new KestraScope(new Dictionary<string, (string, string)>(), new Dictionary<string, string>(), "f", "n", false);

        KestraExpressions.Template("Bearer {{ secret('API_TOKEN') }}", scope, secrets, "workflow:n.f", []).Should().Be("Bearer {{secret:kestra-api_token}}");
        secrets.Required.Single().Name.Should().Be("kestra-api_token");
    }

    #endregion

    #region Kubernetes

    [Fact]
    public void Kubernetes_KubectlJsonList_IsRead()
    {
        var plan = Plan(ImportSource.Kubernetes, ("cronjobs.json", """
            { "apiVersion": "v1", "kind": "List", "items": [
              { "apiVersion": "batch/v1", "kind": "CronJob", "metadata": { "name": "a", "namespace": "x" },
                "spec": { "schedule": "@hourly", "concurrencyPolicy": "Forbid",
                  "jobTemplate": { "spec": { "template": { "spec": { "containers": [ { "name": "c", "image": "alpine", "command": ["sh", "-c", "wget -q -O - https://a.example.com/tick"] } ] } } } } } }
            ] }
            """));

        var job = plan.Items.Single().Job;

        job.JobName.Should().Be(CommandMapping.HttpJobName);
        job.Cron.Should().Be("0 0 * * * *");
        job.ConcurrencyPolicy.Should().Be(ConcurrentExecutionPolicy.Skip);
        plan.Items.Single().OriginalId.Should().Be("x/a");
    }

    #endregion

    #region Hangfire

    [Fact]
    public void Hangfire_RedisHashes_AreRead()
    {
        var plan = Plan(ImportSource.Hangfire, ("redis.json", """
            {
              "{hangfire}:recurring-job:nightly": { "Cron": "0 2 * * *", "Queue": "default", "TimeZoneId": "Europe/Istanbul",
                "Job": "{\"Type\":\"App.Nightly, App\",\"Method\":\"Run\",\"ParameterTypes\":\"[]\",\"Arguments\":\"[]\"}" }
            }
            """));

        var job = plan.Items.Single().Job;

        plan.Items.Single().OriginalId.Should().Be("nightly");
        job.JobName.Should().Be("NightlyJob");
        job.TimeZoneId.Should().Be("Europe/Istanbul");
        job.WorkerId.Should().Be("hangfire-worker");
        plan.Files.Should().Contain(f => f.Path == "stubs/NightlyJob.cs");
    }

    [Fact]
    public void Hangfire_RecurringJobList_AndAWorkerThatOffersTheJob_IsConverted()
    {
        var environment = ImportFixtures.Environment();
        environment.Workers.Add(new ImportWorkerInfo("ported", true, ["ReportJob"]));

        var plan = ImportPlanner.Plan(ImportSource.Hangfire, [new ImportFile { Name = "jobs.json", Content = """
            [ { "Id": "report", "Cron": "0 6 * * 1", "Queue": "default",
                "Job": { "Type": "App.ReportJob, App", "Method": "Execute", "ParameterTypes": "[\"System.Int32\"]", "Arguments": "[\"30\"]" } } ]
            """ }], new ImportOptions { TargetWorkerId = "ported" }, environment);

        var item = plan.Items.Single();

        item.Status.Should().Be(ImportItemStatus.Converted);
        item.Job.IsActive.Should().BeTrue();
        item.Job.JobData["Arg1"]!.GetValue<int>().Should().Be(30);
    }

    [Fact]
    public void Hangfire_TwoMethodsOfOneType_AreTwoJobTypes()
    {
        var plan = Plan(ImportSource.Hangfire, ("jobs.json", """
            [ { "Id": "a", "Cron": "0 6 * * *", "Job": { "Type": "App.Mailer, App", "Method": "SendDigest", "ParameterTypes": "[]", "Arguments": "[]" } },
              { "Id": "b", "Cron": "0 7 * * *", "Job": { "Type": "App.Mailer, App", "Method": "SendReminders", "ParameterTypes": "[]", "Arguments": "[]" } } ]
            """));

        plan.Items.Select(i => i.Job.JobName).Should().BeEquivalentTo(["MailerSendDigestJob", "MailerSendRemindersJob"]);
    }

    [Fact]
    public void Hangfire_NoRecurringJobs_IsRefused()
    {
        var act = () => Plan(ImportSource.Hangfire, ("hash.csv", "Key,Field,Value\nstats:succeeded,Count,1\n"));

        act.Should().Throw<ImportException>().WithMessage("*recurring*");
    }

    #endregion

    #region Quartz

    [Fact]
    public void Quartz_TableExports_AsCsv_AreRead()
    {
        var plan = Plan(ImportSource.Quartz,
            ("QRTZ_JOB_DETAILS.csv", "SCHED_NAME,JOB_NAME,JOB_GROUP,DESCRIPTION,JOB_CLASS_NAME,IS_DURABLE,IS_NONCONCURRENT,IS_UPDATE_DATA,REQUESTS_RECOVERY,JOB_DATA\nS,cleanup,ops,Cleans up,Acme.CleanupJob,1,1,0,0,\nS,poller,ops,,Acme.PollerJob,1,0,0,0,\n"),
            ("QRTZ_TRIGGERS.csv", "SCHED_NAME,TRIGGER_NAME,TRIGGER_GROUP,JOB_NAME,JOB_GROUP,DESCRIPTION,NEXT_FIRE_TIME,PREV_FIRE_TIME,PRIORITY,TRIGGER_STATE,TRIGGER_TYPE,START_TIME,END_TIME,CALENDAR_NAME,MISFIRE_INSTR,JOB_DATA\nS,nightly,ops,cleanup,ops,,0,0,5,PAUSED,CRON,638700000000000000,0,,0,\nS,fast,ops,poller,ops,,0,0,5,WAITING,SIMPLE,638700000000000000,0,,0,\n"),
            ("QRTZ_CRON_TRIGGERS.csv", "SCHED_NAME,TRIGGER_NAME,TRIGGER_GROUP,CRON_EXPRESSION,TIME_ZONE_ID\nS,nightly,ops,0 30 1 ? * SUN-THU,Turkey Standard Time\n"),
            ("QRTZ_SIMPLE_TRIGGERS.csv", "SCHED_NAME,TRIGGER_NAME,TRIGGER_GROUP,REPEAT_COUNT,REPEAT_INTERVAL,TIMES_TRIGGERED\nS,fast,ops,-1,30000,100\n"));

        var cleanup = plan.Items.Single(i => i.OriginalId.StartsWith("ops.cleanup", StringComparison.Ordinal)).Job;
        var poller = plan.Items.Single(i => i.OriginalId.StartsWith("ops.poller", StringComparison.Ordinal)).Job;

        cleanup.Cron.Should().Be("0 30 1 * * SUN-THU");
        cleanup.TimeZoneId.Should().Be("Europe/Istanbul");
        cleanup.IsActive.Should().BeFalse();
        cleanup.ConcurrencyPolicy.Should().Be(ConcurrentExecutionPolicy.Skip);
        poller.Cron.Should().Be("0/30 * * * * *");
        poller.ConcurrencyPolicy.Should().Be(ConcurrentExecutionPolicy.Queue);
    }

    [Fact]
    public void Quartz_TableExports_AsOneJsonObject_AreRead()
    {
        var plan = Plan(ImportSource.Quartz, ("qrtz.json", """
            {
              "qrtz_job_details": [ { "sched_name": "S", "job_name": "j", "job_group": "g", "job_class_name": "Acme.J", "is_nonconcurrent": "t" } ],
              "qrtz_triggers": [ { "sched_name": "S", "trigger_name": "t", "trigger_group": "g", "job_name": "j", "job_group": "g", "trigger_state": "WAITING", "trigger_type": "CRON" } ],
              "qrtz_cron_triggers": [ { "sched_name": "S", "trigger_name": "t", "trigger_group": "g", "cron_expression": "0 0 12 ? * MON#1", "time_zone_id": "UTC" } ]
            }
            """));

        plan.Items.Single().Job.Cron.Should().Be("0 0 12 * * MON#1");
    }

    [Fact]
    public void Quartz_UnnamedTableExport_IsRefused()
    {
        var act = () => Plan(ImportSource.Quartz, ("export.csv", "A,B\n1,2\n"));

        act.Should().Throw<ImportException>().WithMessage("*Name the file after the table*");
    }

    #endregion

    #region Temporal

    [Fact]
    public void Temporal_JsonLines_AreRead()
    {
        var plan = Plan(ImportSource.Temporal, ("list.jsonl", """
            {"scheduleId":"a","info":{"spec":{"cronString":["0 1 * * *"]},"workflowType":{"name":"A"}}}
            {"scheduleId":"b","info":{"spec":{"interval":[{"interval":"3600s"}]},"workflowType":{"name":"B"},"paused":true}}
            """));

        plan.Items.Select(i => i.OriginalId).Should().BeEquivalentTo(["a", "b"]);
        plan.Items.Single(i => i.OriginalId == "b").Job.IsActive.Should().BeFalse();
        plan.Notes.Should().Contain(n => n.Level == ImportNoteLevel.Unsupported && n.Message.Contains("cannot be imported"));
    }

    [Fact]
    public void Temporal_EncryptedPayload_IsNotRead()
    {
        var plan = Plan(ImportSource.Temporal, ("d.json", """
            {"scheduleId":"s","schedule":{"spec":{"cronString":["0 1 * * *"]},"action":{"startWorkflow":{"workflowType":{"name":"W"},"taskQueue":{"name":"q"},
             "input":{"payloads":[{"metadata":{"encoding":"YmluYXJ5L2VuY3J5cHRlZA=="},"data":"c2VjcmV0"}]}}}}}
            """));

        var item = plan.Items.Single();

        item.Notes.Should().Contain(n => n.Message.Contains("binary/encrypted"));
        item.Job.JobData.ToJsonString().Should().NotContain("c2VjcmV0");
        item.Job.WorkerId.Should().Be("q");
    }

    #endregion

    [Fact]
    public void Reimport_OfTheSameContent_IsSkipped_AndOfChangedContentIsAnUpdate()
    {
        var first = ImportFixtures.Plan(ImportSource.Crontab, "crontab");
        var environment = ImportFixtures.Environment();

        foreach (var item in first.Items.Where(i => i.Job != null))
            environment.Imported.Add(new ImportedItemInfo("crontab", "Job", item.OriginalId, Guid.CreateVersion7(), item.ContentHash, true));

        var again = ImportPlanner.Plan(ImportSource.Crontab, ImportFixtures.Files("crontab"), new ImportOptions(), environment);

        again.Items.Where(i => i.Job != null).Should().OnlyContain(i => i.Action == ImportAction.Skip);

        var changed = ImportPlanner.Plan(ImportSource.Crontab, [.. ImportFixtures.Files("crontab").Select(f => new ImportFile { Name = f.Name, Content = f.Content.Replace("*/5 * * * *", "*/10 * * * *") })], new ImportOptions(), environment);

        changed.Items.Single(i => i.Job?.Cron == "0 */10 * * * *").Action.Should().Be(ImportAction.Update);
        changed.Summary.Updates.Should().Be(1);
    }

    [Fact]
    public void Reimport_OfAnItemChangedInMilvaion_LeavesItAlone()
    {
        var first = ImportFixtures.Plan(ImportSource.Crontab, "crontab");
        var environment = ImportFixtures.Environment();
        var item = first.Items.First(i => i.Job != null);

        environment.Imported.Add(new ImportedItemInfo("crontab", "Job", item.OriginalId, Guid.CreateVersion7(), "old-hash", true, ChangedSince: true));

        var again = ImportPlanner.Plan(ImportSource.Crontab, ImportFixtures.Files("crontab"), new ImportOptions(), environment);

        again.Items.Single(i => i.Key == item.Key).Action.Should().Be(ImportAction.Skip);
    }
}
