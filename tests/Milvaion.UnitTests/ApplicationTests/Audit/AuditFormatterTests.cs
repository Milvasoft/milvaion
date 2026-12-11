using FluentAssertions;
using Milvaion.Application.Audit;
using Milvaion.Application.Features.AuditForwarders;
using Milvaion.Domain.Enums;
using System.Text;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Audit;

[Trait("Application Unit Tests", "Audit formats: CEF, LEEF, syslog framing, Splunk HEC and OTLP.")]
public class AuditFormatterTests
{
    private static AuditEvent Event(AuditOutcome outcome = AuditOutcome.Success, UserActivity activity = UserActivity.UpdateScheduledJob) => new()
    {
        Id = 12,
        ChainIndex = 34,
        Time = new DateTimeOffset(2026, 12, 11, 9, 30, 15, 123, TimeSpan.Zero),
        Activity = activity,
        UserName = "ali|veli=x",
        ActorType = AuditActorType.User,
        IpAddress = "10.0.0.5",
        UserAgent = "Mozilla\n5.0",
        TargetType = "ScheduledJob",
        TargetId = "0193",
        Outcome = outcome,
        ProjectId = 2,
        CorrelationId = "4bf92f3577b34da6a3ce929d0e0e4736",
        Details = """{"reason":"a^b"}""",
        Hash = new string('a', 64)
    };

    [Fact]
    public void ToCef_ShouldEscapeHeaderAndExtensionValues()
    {
        var cef = AuditEventFormatter.ToCef(Event(), "2.5.0");

        cef.Should().StartWith("CEF:0|Milvasoft|Milvaion|2.5.0|UpdateScheduledJob|Update scheduled job|3|");
        cef.Should().Contain(@"suser=ali|veli\=x");
        cef.Should().Contain(@"requestClientApplication=Mozilla\n5.0");
        cef.Should().Contain("rt=1796981415123").And.Contain("src=10.0.0.5").And.Contain("cs1Label=projectId cs1=2");
        cef.Should().NotContain("\n");
    }

    [Fact]
    public void ToCef_ShouldLeaveOutEmptyFields_AndTheirLabels()
    {
        var cef = AuditEventFormatter.ToCef(Event() with { ProjectId = null, IpAddress = "not-an-ip" }, "2.5.0");

        cef.Should().NotContain("cs1Label").And.NotContain("src=");
    }

    [Fact]
    public void ToLeef_ShouldUseTheCaretDelimiter_AndKeepItOutOfValues()
    {
        var leef = AuditEventFormatter.ToLeef(Event(AuditOutcome.Denied, UserActivity.AccessDenied), "2.5.0");

        leef.Should().StartWith("LEEF:2.0|Milvasoft|Milvaion|2.5.0|AccessDenied|^|devTime=2026-12-11T09:30:15.123Z^");
        leef.Should().Contain("^sev=7^").And.Contain("^cat=Authorization^").And.Contain("details={\"reason\":\"a b\"}");
        leef.Should().NotContain("\n");
    }

    [Fact]
    public void ToSyslog_ShouldWriteRfc5424_WithPriorityFromFacilityAndSeverity()
    {
        var line = AuditEventFormatter.ToSyslog(Event(AuditOutcome.Failed), 13, "api host", "milvaion", "body");

        // Facility 13, severity 4 (warning): 13 * 8 + 4.
        line.Should().Be("<108>1 2026-12-11T09:30:15.123000Z apihost milvaion - UpdateScheduledJob - body");
        AuditEventFormatter.ToSyslog(Event(), 13, "h", "a", "b").Should().StartWith("<110>1 ");
    }

    [Fact]
    public void OctetCounted_ShouldPrefixTheLengthInBytes()
    {
        var frame = AuditEventFormatter.OctetCounted("ü1");

        Encoding.UTF8.GetString(frame).Should().Be("3 ü1");
    }

    [Fact]
    public void ToSplunkHec_ShouldWrapTheEvent()
    {
        var hec = JsonNode.Parse(AuditEventFormatter.ToSplunkHec(Event(), "host1", "security", null))!;

        hec["time"]!.GetValue<double>().Should().Be(1796981415.123);
        hec["index"]!.GetValue<string>().Should().Be("security");
        hec["sourcetype"]!.GetValue<string>().Should().Be("milvaion:audit");
        hec["event"]!["activity"]!.GetValue<string>().Should().Be("UpdateScheduledJob");
        hec["event"]!["details"]!["reason"]!.GetValue<string>().Should().Be("a^b");
    }

    [Fact]
    public void ToOtlp_ShouldWriteAnExportLogsRequest()
    {
        var otlp = JsonNode.Parse(AuditEventFormatter.ToOtlp([Event(), Event(AuditOutcome.Denied)], "host1", "2.5.0"))!;

        var records = otlp["resourceLogs"]![0]!["scopeLogs"]![0]!["logRecords"]!.AsArray();

        records.Should().HaveCount(2);
        records[0]!["timeUnixNano"]!.GetValue<string>().Should().Be("1796981415123000000");
        records[0]!["traceId"]!.GetValue<string>().Should().Be("4bf92f3577b34da6a3ce929d0e0e4736");
        records[1]!["severityText"]!.GetValue<string>().Should().Be("WARN");
        records[0]!["attributes"]!.AsArray().Select(a => a!["key"]!.GetValue<string>()).Should().Contain(["user.name", "client.address", "milvaion.audit.activity"]);
    }

    [Fact]
    public void Settings_ShouldFilterByOutcomeAndActivity()
    {
        var settings = new AuditForwarderSettings { Outcomes = [AuditOutcome.Denied, AuditOutcome.Failed], ExcludedActivities = [UserActivity.AccessDenied] };

        settings.Accepts(Event()).Should().BeFalse();
        settings.Accepts(Event(AuditOutcome.Failed)).Should().BeTrue();
        settings.Accepts(Event(AuditOutcome.Denied, UserActivity.AccessDenied)).Should().BeFalse();
        new AuditForwarderSettings().Accepts(Event()).Should().BeTrue();
    }

    [Fact]
    public void Merge_ShouldKeepTheStoredCredential_OnlyForTheSameDestination()
    {
        var stored = new AuditForwarderSettings { Url = "https://splunk.local:8088/services/collector", AuthHeaderName = "Authorization", AuthHeaderValue = "Splunk abc" };

        AuditForwarderRules.Merge(AuditForwarderType.Http, new AuditForwarderSettings { Url = "https://splunk.local:8088/services/collector/event", AuthHeaderName = "Authorization" }, stored)
                           .AuthHeaderValue.Should().Be("Splunk abc");

        AuditForwarderRules.Merge(AuditForwarderType.Http, new AuditForwarderSettings { Url = "https://evil.example/collect", AuthHeaderName = "Authorization" }, stored)
                           .AuthHeaderValue.Should().BeNull();
    }

    [Theory]
    [InlineData(AuditForwarderType.Syslog, "siem.local", null, true)]
    [InlineData(AuditForwarderType.Syslog, "two hosts", null, false)]
    [InlineData(AuditForwarderType.Http, null, "https://collector.local/ingest", true)]
    [InlineData(AuditForwarderType.Http, null, "https://user:pass@collector.local", false)]
    [InlineData(AuditForwarderType.Otlp, null, "http://otel-collector:4318", true)]
    [InlineData(AuditForwarderType.Otlp, null, "ftp://otel", false)]
    public void Validate_ShouldCheckTheDestination(AuditForwarderType type, string host, string url, bool valid)
        => (AuditForwarderRules.Validate(type, new AuditForwarderSettings { Host = host, Url = url }) is null).Should().Be(valid);
}
