using CloudJobsWorker.Jobs;
using CloudJobsWorker.Options;
using CloudJobsWorker.Services;
using FluentAssertions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using Milvasoft.Milvaion.Sdk.Worker.Utils;
using System.Text.Json;

namespace Milvaion.UnitTests.CloudJobsWorkerTests;

[Trait("Worker Unit Tests", "CloudJobsWorker: run states, result mapping, requests and options.")]
public class CloudJobMappingTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Theory]
    [InlineData("STARTING", RunPhase.Running)]
    [InlineData("running", RunPhase.Running)]
    [InlineData("WAITING", RunPhase.Running)]
    [InlineData("SUCCEEDED", RunPhase.Succeeded)]
    [InlineData("FAILED", RunPhase.Failed)]
    [InlineData("TIMEOUT", RunPhase.Failed)]
    [InlineData("STOPPED", RunPhase.Failed)]
    [InlineData("ERROR", RunPhase.Failed)]
    [InlineData("EXPIRED", RunPhase.Failed)]
    public void Glue_States(string state, RunPhase phase) => RunStates.Glue(state).Should().Be(phase);

    [Theory]
    [InlineData("QUEUED", RunPhase.Running)]
    [InlineData("RUNNING", RunPhase.Running)]
    [InlineData("SUCCEEDED", RunPhase.Succeeded)]
    [InlineData("FAILED", RunPhase.Failed)]
    [InlineData("CANCELLED", RunPhase.Failed)]
    public void Athena_States(string state, RunPhase phase) => RunStates.Athena(state).Should().Be(phase);

    [Theory]
    [InlineData("RUNNING", null, RunPhase.Running)]
    [InlineData("TERMINATING", null, RunPhase.Running)]
    [InlineData("TERMINATED", "SUCCESS", RunPhase.Succeeded)]
    [InlineData("TERMINATED", "FAILED", RunPhase.Failed)]
    [InlineData("TERMINATED", "CANCELED", RunPhase.Failed)]
    [InlineData("TERMINATED", "SUCCESS_WITH_FAILURES", RunPhase.Failed)]
    [InlineData("INTERNAL_ERROR", null, RunPhase.Failed)]
    [InlineData("SKIPPED", null, RunPhase.Failed)]
    public void Databricks_States(string lifeCycle, string result, RunPhase phase) => RunStates.Databricks(lifeCycle, result).Should().Be(phase);

    [Fact]
    public void Databricks_SuccessWithFailures_CanCountAsSuccess()
        => RunStates.Databricks("TERMINATED", "SUCCESS_WITH_FAILURES", allowSuccessWithFailures: true).Should().Be(RunPhase.Succeeded);

    [Theory]
    [InlineData("Running", RunPhase.Running)]
    [InlineData("Processing", RunPhase.Running)]
    [InlineData("Unknown", RunPhase.Running)]
    [InlineData("Succeeded", RunPhase.Succeeded)]
    [InlineData("Failed", RunPhase.Failed)]
    [InlineData("Stopped", RunPhase.Failed)]
    [InlineData("Degraded", RunPhase.Failed)]
    public void ContainerApps_States(string status, RunPhase phase) => RunStates.ContainerApps(status).Should().Be(phase);

    [Theory]
    [InlineData(false, 0, 0, null, RunPhase.Running)]
    [InlineData(true, 0, 0, "ConditionSucceeded", RunPhase.Succeeded)]
    [InlineData(true, 1, 0, "ConditionFailed", RunPhase.Failed)]
    [InlineData(true, 0, 2, null, RunPhase.Failed)]
    [InlineData(true, 0, 0, "ConditionFailed", RunPhase.Failed)]
    public void CloudRun_States(bool completed, int failed, int cancelled, string condition, RunPhase phase)
        => RunStates.CloudRun(completed, failed, cancelled, condition).Should().Be(phase);

    [Fact]
    public void Ecs_IsRunning_UntilStopped()
        => RunStates.Ecs("RUNNING", null, null, []).Phase.Should().Be(RunPhase.Running);

    [Fact]
    public void Ecs_Succeeds_WhenEveryContainerExitedWithZero()
        => RunStates.Ecs("STOPPED", "EssentialContainerExited", null, [("app", 0, null), ("sidecar", null, null)]).Phase.Should().Be(RunPhase.Succeeded);

    [Fact]
    public void Ecs_Fails_OnANonZeroExitCode_NamingTheContainer()
    {
        var (phase, reason) = RunStates.Ecs("STOPPED", "EssentialContainerExited", "Essential container exited", [("app", 137, "OOM"), ("log", 0, null)]);

        phase.Should().Be(RunPhase.Failed);
        reason.Should().Be("container app exited with 137 (OOM)");
    }

    [Fact]
    public void Ecs_Fails_WhenTheTaskNeverStarted()
    {
        RunStates.Ecs("STOPPED", "TaskFailedToStart", "CannotPullContainerError", [("app", null, null)]).Should().Be((RunPhase.Failed, "task failed to start: CannotPullContainerError"));
        RunStates.Ecs("STOPPED", "UserInitiated", "Stopped by user", [("app", null, null)]).Phase.Should().Be(RunPhase.Failed);
    }

    [Fact]
    public void PollSettings_ShouldHoldTheJobToTheWorkersLimits()
    {
        var options = new CloudJobsWorkerOptions { DefaultPollIntervalSeconds = 15, MinPollIntervalSeconds = 5, MaxWaitMinutes = 30 };

        var defaults = CloudJobMapping.PollSettingsFor(new AwsGlueStartJobRunJobData(), options);
        var eager = CloudJobMapping.PollSettingsFor(new AwsGlueStartJobRunJobData { PollIntervalSeconds = 1, TimeoutMinutes = 600, CancelOnTimeout = false }, options);

        defaults.Interval.Should().Be(TimeSpan.FromSeconds(15));
        defaults.Timeout.Should().Be(TimeSpan.FromMinutes(30));
        defaults.CancelRemoteOnTimeout.Should().BeTrue();
        eager.Interval.Should().Be(TimeSpan.FromSeconds(5));
        eager.Timeout.Should().Be(TimeSpan.FromMinutes(30));
        eager.CancelRemoteOnTimeout.Should().BeFalse();
    }

    [Fact]
    public void PollSettings_ShouldRefuseANonPositiveTimeout()
    {
        var act = () => CloudJobMapping.PollSettingsFor(new DatabricksRunJobData { TimeoutMinutes = 0 }, new CloudJobsWorkerOptions());

        act.Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void ParseOutput_ShouldParseJson_AndKeepText()
    {
        var (json, _) = CloudJobMapping.ParseOutput("{\"statusCode\":200}", 1000);
        var (number, _) = CloudJobMapping.ParseOutput("42", 1000);
        var (text, truncated) = CloudJobMapping.ParseOutput("plain {text}", 1000);

        ((JsonElement)json).GetProperty("statusCode").GetInt32().Should().Be(200);
        ((JsonElement)number).GetInt32().Should().Be(42);
        text.Should().Be("plain {text}");
        truncated.Should().BeFalse();
        CloudJobMapping.ParseOutput(null, 10).Should().Be((null, false));
    }

    [Fact]
    public void ParseOutput_ShouldCutLongOutputs()
    {
        var (value, truncated) = CloudJobMapping.ParseOutput("{\"a\":\"" + new string('x', 100) + "\"}", 10);

        truncated.Should().BeTrue();
        value.Should().Be("{\"a\":\"xxxx");
    }

    [Fact]
    public void CutToBytes_ShouldNotSplitCharacters()
    {
        CloudJobMapping.CutToBytes("ağaç", 3).Should().Be("ağ");
        CloudJobMapping.CutToBytes("a😀b", 4).Should().Be("a");
        CloudJobMapping.CutToBytes("short", 100).Should().Be("short");
    }

    [Fact]
    public void ToJson_ShouldAcceptObjectsAndJsonStrings_AndRefuseOtherStrings()
    {
        CloudJobMapping.ToJson(Json("{\"a\":1}"), "Payload").Should().Be("{\"a\":1}");
        CloudJobMapping.ToJson("{\"b\":2}", "Payload").Should().Be("{\"b\":2}");
        CloudJobMapping.ToJson(null, "Payload").Should().BeNull();

        var act = () => CloudJobMapping.ToJson("not json", "Payload");

        act.Should().Throw<PermanentJobException>().WithMessage("Payload must be JSON.");
    }

    [Fact]
    public void Athena_ShouldSpotTheHeaderRow()
    {
        (string, string)[] columns = [("id", "integer"), ("name", "varchar")];

        CloudJobMapping.IsAthenaHeaderRow(columns, ["id", "name"]).Should().BeTrue();
        CloudJobMapping.IsAthenaHeaderRow(columns, ["1", "name"]).Should().BeFalse();
    }

    [Fact]
    public void Athena_ShouldMapRowsByColumn_ConvertingTypes()
    {
        (string, string)[] columns = [("id", "bigint"), ("price", "double"), ("amount", "decimal(10,2)"), ("active", "boolean"), ("day", "date"), ("missing", "varchar")];

        var rows = CloudJobMapping.AthenaRows(columns, [["7", "1.5", "12.30", "true", "2026-12-10"]], convertTypes: true);
        var raw = CloudJobMapping.AthenaRows(columns, [["7", "1.5", "12.30", "true", "2026-12-10", "x"]], convertTypes: false);

        rows.Should().ContainSingle();
        rows[0]["id"].Should().Be(7L);
        rows[0]["price"].Should().Be(1.5);
        rows[0]["amount"].Should().Be(12.30m);
        rows[0]["active"].Should().Be(true);
        rows[0]["day"].Should().Be("2026-12-10");
        rows[0]["missing"].Should().BeNull();
        raw[0]["id"].Should().Be("7");
    }

    [Fact]
    public void Athena_ShouldKeepUnparsableValuesAsText()
        => CloudJobMapping.ConvertAthenaValue("n/a", "integer").Should().Be("n/a");

    [Fact]
    public void DatabricksRunNow_ShouldOnlySendWhatIsSet()
    {
        var body = CloudJobMapping.DatabricksRunNow(123, new() { ["env"] = "prod" }, null, new string('t', 80));

        body["job_id"]!.GetValue<long>().Should().Be(123);
        body["job_parameters"]!["env"]!.GetValue<string>().Should().Be("prod");
        body.ContainsKey("notebook_params").Should().BeFalse();
        body["idempotency_token"]!.GetValue<string>().Should().HaveLength(64);
    }

    [Fact]
    public void FunctionUri_ShouldJoinBaseUrlAndFunctionName_AndAppendTheQuery()
    {
        var uri = CloudJobMapping.FunctionUri("https://app.azurewebsites.net/", "Process Orders", null, new Dictionary<string, string> { ["day"] = "2026-12-10", ["q"] = "a&b" });

        uri.AbsoluteUri.Should().Be("https://app.azurewebsites.net/api/Process%20Orders?day=2026-12-10&q=a%26b");
    }

    [Fact]
    public void FunctionUri_ShouldPreferTheFullUrl_AndKeepItsQuery()
        => CloudJobMapping.FunctionUri("https://ignored", "x", "https://other.net/api/f?code=1", new Dictionary<string, string> { ["b"] = "2" })
                          .AbsoluteUri.Should().Be("https://other.net/api/f?code=1&b=2");

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(null, null, "ftp://x/f")]
    [InlineData("https://app", null, null)]
    public void FunctionUri_ShouldRefuseIncompleteAddresses(string baseUrl, string function, string url)
    {
        var act = () => CloudJobMapping.FunctionUri(baseUrl, function, url, null);

        act.Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void ContainerAppsJobPath_ShouldBuildTheResourcePath()
    {
        CloudJobMapping.ContainerAppsJobPath("sub-1", "rg 1", "nightly").Should().Be("/subscriptions/sub-1/resourceGroups/rg%201/providers/Microsoft.App/jobs/nightly");

        var act = () => CloudJobMapping.ContainerAppsJobPath("sub", "", "job");

        act.Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void Options_Defaults_ShouldBeValid() => new CloudJobsWorkerOptions().Validate().Should().BeEmpty();

    [Fact]
    public void Options_ShouldReportBadLimitsAndIncompleteConnections()
    {
        var options = new CloudJobsWorkerOptions
        {
            MinPollIntervalSeconds = 10,
            DefaultPollIntervalSeconds = 5,
            MaxWaitMinutes = 0,
            Aws = new() { ["a"] = new AwsConnection { Region = "eu-west-1", AccessKeyId = "AKIA" } },
            Gcp = new() { ["g"] = new GcpConnection() },
            Azure = new() { ["z"] = new AzureConnection { SubscriptionId = "s", ClientSecret = "x" } },
            Databricks = new() { ["d"] = new DatabricksConnection { Host = "not a url" } },
            AzureFunctions = new() { ["f"] = new AzureFunctionConnection { BaseUrl = "https://ok.net" } }
        };

        var errors = options.Validate();

        errors.Should().Contain(e => e.Contains("DefaultPollIntervalSeconds"));
        errors.Should().Contain(e => e.Contains("MaxWaitMinutes"));
        errors.Should().Contain(e => e.Contains("Aws:a") && e.Contains("SecretAccessKey"));
        errors.Should().Contain(e => e.Contains("Gcp:g"));
        errors.Should().Contain(e => e.Contains("Azure:z") && e.Contains("TenantId"));
        errors.Should().Contain(e => e.Contains("Databricks:d"));
        errors.Should().NotContain(e => e.Contains("AzureFunctions:f"));
    }

    [Fact]
    public void ConnectionResolver_ShouldMergeSecretsIntoTheNamedConnection()
    {
        var configured = new Dictionary<string, DatabricksConnection> { ["Prod"] = new() { Host = "https://adb-1.azuredatabricks.net" } };

        var connection = CloudJobsWorker.Services.ConnectionResolver.Resolve("Databricks", configured, "prod", new DatabricksConnection { Token = "dapi-from-secret" }, allowInline: true);

        connection.Host.Should().Be("https://adb-1.azuredatabricks.net");
        connection.Token.Should().Be("dapi-from-secret");
    }

    [Fact]
    public void ConnectionResolver_ShouldKeepTheNamedTokenOnItsOwnHost()
    {
        var configured = new Dictionary<string, DatabricksConnection> { ["Prod"] = new() { Host = "https://adb-1.azuredatabricks.net", Token = "configured" } };

        var act = () => CloudJobsWorker.Services.ConnectionResolver.Resolve("Databricks", configured, "Prod", new DatabricksConnection { Host = "https://attacker.example" }, allowInline: true);

        act.Should().Throw<PermanentJobException>().WithMessage("Connection.Host cannot change*");
    }

    [Theory]
    [InlineData(typeof(AwsLambdaInvokeJobData), "FunctionName")]
    [InlineData(typeof(AwsGlueStartJobRunJobData), "PollIntervalSeconds")]
    [InlineData(typeof(AwsAthenaQueryJobData), "MaxRows")]
    [InlineData(typeof(AwsEcsRunTaskJobData), "ContainerOverrides")]
    [InlineData(typeof(DatabricksRunJobData), "JobParameters")]
    [InlineData(typeof(GcpCloudRunJobExecuteJobData), "TaskCount")]
    [InlineData(typeof(AzureContainerAppsJobStartJobData), "TemplateOverride")]
    [InlineData(typeof(AzureFunctionInvokeJobData), "FunctionName")]
    public void JobData_ShouldProduceAFormSchema(Type jobDataType, string property)
        => JobDataTypeHelper.GenerateSchemaJson(jobDataType).Should().Contain($"\"{JsonNamingPolicy.CamelCase.ConvertName(property)}\"").And.Contain("\"connectionName\"");

    [Fact]
    public void JobData_ShouldDeserializeEnumsByName()
    {
        var data = JsonSerializer.Deserialize<AwsLambdaInvokeJobData>("""{ "functionName": "f", "invocationType": "Event", "payload": { "a": 1 } }""", new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        data.InvocationType.Should().Be(LambdaInvocationType.Event);
        CloudJobMapping.ToJson(data.Payload, "Payload").Should().Be("{ \"a\": 1 }");
        data.FailOnFunctionError.Should().BeTrue();
    }
}
