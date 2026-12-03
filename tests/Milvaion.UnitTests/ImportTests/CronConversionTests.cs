using FluentAssertions;
using Milvaion.Application.Importing;
using Milvaion.Application.Importing.Sources;
using Milvaion.Application.Utils.Scheduling;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ImportTests;

/// <summary>
/// Cron conversion of every source: valid, invalid and edge cases, time zones and daylight saving time.
/// </summary>
[Trait("Application Unit Tests", "Cron conversion of imports.")]
public class CronConversionTests
{
    private static readonly ImportEnvironment _environment = ImportFixtures.Environment();

    #region Unix (crontab, Kubernetes)

    [Theory]
    [InlineData("*/5 * * * *", "0 */5 * * * *")]
    [InlineData("30 2 * * *", "0 30 2 * * *")]
    [InlineData("0 9 * * MON-FRI", "0 0 9 * * MON-FRI")]
    [InlineData("0 0 1,15 * *", "0 0 0 1,15 * *")]
    [InlineData("0 22 * * 7", "0 0 22 * * 7")]
    [InlineData("15 10   *  * \t 1", "0 15 10 * * 1")]
    [InlineData("@yearly", "0 0 0 1 1 *")]
    [InlineData("@annually", "0 0 0 1 1 *")]
    [InlineData("@monthly", "0 0 0 1 * *")]
    [InlineData("@weekly", "0 0 0 * * 0")]
    [InlineData("@daily", "0 0 0 * * *")]
    [InlineData("@midnight", "0 0 0 * * *")]
    [InlineData("@hourly", "0 0 * * * *")]
    [InlineData("@every 15m", "0 0/15 * * * *")]
    public void Unix_FiveFieldsAndMacros_BecomeSixFields(string expression, string expected)
    {
        var result = CronConversion.FromUnix(expression);

        result.Ok.Should().BeTrue();
        result.Cron.Should().Be(expected);
        result.NeedsAttention.Should().BeFalse();
    }

    [Theory]
    [InlineData("@reboot", "@reboot")]
    [InlineData("61 * * * *", "not a cron")]
    [InlineData("* * * *", "4 fields")]
    [InlineData("0 0 32 * *", "not a cron")]
    [InlineData("0 0 * 13 *", "not a cron")]
    [InlineData("@fortnightly", "not a cron macro")]
    [InlineData("", "empty")]
    [InlineData("0 0 * * * *", "6 fields")]
    public void Unix_Invalid_IsUnsupportedWithTheReason(string expression, string reason)
    {
        var result = CronConversion.FromUnix(expression);

        result.Ok.Should().BeFalse();
        result.Notes.Should().ContainSingle(n => n.Level == ImportNoteLevel.Unsupported).Which.Message.Should().Contain(reason);
    }

    [Fact]
    public void Unix_DayOfMonthAndDayOfWeek_NeedAttention_BecauseCronOrsThemAndMilvaionAndsThem()
    {
        var result = CronConversion.FromUnix("0 4 1 * 1");

        result.Cron.Should().Be("0 0 4 1 * 1");
        result.NeedsAttention.Should().BeTrue();
        result.Notes.Single().Message.Should().Contain("either");
    }

    [Theory]
    [InlineData("CRON_TZ=Europe/Istanbul 0 9 * * *", "Europe/Istanbul")]
    [InlineData("TZ=America/New_York 30 6 * * 1-5", "America/New_York")]
    [InlineData("CRON_TZ=UTC 0 0 * * *", "UTC")]
    public void Unix_ZonePrefix_GivesTheTimeZone(string expression, string zone)
    {
        var result = CronConversion.FromUnix(expression);

        result.Ok.Should().BeTrue();
        result.TimeZoneId.Should().Be(zone);
    }

    [Fact]
    public void Unix_UnknownZonePrefix_KeepsTheScheduleAndFlagsTheZone()
    {
        var result = CronConversion.FromUnix("CRON_TZ=Mars/Olympus 0 9 * * *");

        result.Cron.Should().Be("0 0 9 * * *");
        result.TimeZoneId.Should().BeNull();
        result.NeedsAttention.Should().BeTrue();
    }

    [Theory]
    [InlineData("0 0 9 * * *", "0 0 9 * * *")]
    [InlineData("0 0 9 * * * *", "0 0 9 * * *")]
    public void Unix_WithSeconds_TakesSixAndSevenFields(string expression, string expected)
        => CronConversion.FromUnix(expression, allowSeconds: true).Cron.Should().Be(expected);

    [Fact]
    public void Unix_WithAYear_IsFlaggedAndTheYearDropped()
    {
        var result = CronConversion.FromUnix("0 0 9 * * * 2027", allowSeconds: true);

        result.Cron.Should().Be("0 0 9 * * *");
        result.NeedsAttention.Should().BeTrue();
    }

    #endregion

    #region Quartz

    [Theory]
    [InlineData("0 0 12 * * ?", "0 0 12 * * *")]
    [InlineData("0 15 10 ? * *", "0 15 10 * * *")]
    [InlineData("0 0/5 14 * * ?", "0 0/5 14 * * *")]
    [InlineData("0 15 10 ? * MON-FRI", "0 15 10 * * MON-FRI")]
    [InlineData("0 15 10 ? * 2-6", "0 15 10 * * 1-5")]
    [InlineData("0 15 10 ? * 1", "0 15 10 * * 0")]
    [InlineData("0 15 10 ? * 7", "0 15 10 * * 6")]
    [InlineData("0 15 10 ? * 1,7", "0 15 10 * * 0,6")]
    [InlineData("0 15 10 L * ?", "0 15 10 L * *")]
    [InlineData("0 15 10 L-2 * ?", "0 15 10 L-2 * *")]
    [InlineData("0 0 18 LW * ?", "0 0 18 LW * *")]
    [InlineData("0 0 12 15W * ?", "0 0 12 15W * *")]
    [InlineData("0 15 10 ? * 6L", "0 15 10 * * 5L")]
    [InlineData("0 15 10 ? * 6#3", "0 15 10 * * 5#3")]
    [InlineData("0 15 10 ? * FRI#3", "0 15 10 * * FRI#3")]
    [InlineData("0 15 10 ? * L", "0 15 10 * * 6")]
    [InlineData("0 0 12 1/5 * ?", "0 0 12 1/5 * *")]
    [InlineData("0 11 11 11 11 ?", "0 11 11 11 11 *")]
    [InlineData("0 15 10 ? * * *", "0 15 10 * * *")]
    public void Quartz_IsConverted(string expression, string expected)
    {
        var result = CronConversion.FromQuartz(expression);

        result.Ok.Should().BeTrue(string.Join(", ", result.Notes.Select(n => n.Message)));
        result.Cron.Should().Be(expected);
        result.NeedsAttention.Should().BeFalse();
    }

    [Theory]
    [InlineData("0 15 10 ? * MON 2026")]
    [InlineData("0 15 10 ? * MON-FRI 2026-2027")]
    public void Quartz_WithYears_IsFlagged(string expression)
    {
        var result = CronConversion.FromQuartz(expression);

        result.Ok.Should().BeTrue();
        result.NeedsAttention.Should().BeTrue();
        result.Notes.Should().Contain(n => n.Message.Contains("year"));
    }

    [Theory]
    [InlineData("0 15 10 15 * MON", "'?'")]
    [InlineData("0 15 10 ? * 8", "1-7")]
    [InlineData("0 15 10 ? *", "six or seven")]
    [InlineData("0 15 25 ? * *", "not a cron")]
    [InlineData("", "empty")]
    public void Quartz_Invalid_IsUnsupported(string expression, string reason)
    {
        var result = CronConversion.FromQuartz(expression);

        result.Ok.Should().BeFalse();
        string.Join(" ", result.Notes.Select(n => n.Message)).Should().Contain(reason);
    }

    [Fact]
    public void Quartz_ThirdFriday_RunsOnTheThirdFridayOfTheMonth()
    {
        var cron = CronConversion.FromQuartz("0 30 9 ? * 6#3").Cron;
        var next = ZonedCron.GetNextOccurrence(cron, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), "UTC");

        next.Should().Be(new DateTime(2026, 12, 18, 9, 30, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void Quartz_LastWeekday_RunsOnTheLastWeekdayOfTheMonth()
    {
        var cron = CronConversion.FromQuartz("0 0 18 LW * ?").Cron;
        var next = ZonedCron.GetNextOccurrence(cron, new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc), "UTC");

        // 31 January 2027 is a Sunday.
        next.Should().Be(new DateTime(2027, 1, 29, 18, 0, 0, DateTimeKind.Utc));
    }

    #endregion

    #region Intervals (Quartz simple triggers, Temporal, n8n)

    [Theory]
    [InlineData(10, 0, "0/10 * * * * *")]
    [InlineData(300, 0, "0 0/5 * * * *")]
    [InlineData(1800, 300, "0 5/30 * * * *")]
    [InlineData(7200, 0, "0 0 0/2 * * *")]
    [InlineData(86400, 0, "0 0 0 * * *")]
    [InlineData(86400, 3600 * 6 + 60 * 15, "0 15 6 * * *")]
    [InlineData(604800, 0, "0 0 0 * * 0")]
    public void Interval_ThatDividesItsPeriod_IsExact(int seconds, int offset, string expected)
    {
        var result = CronConversion.FromInterval(TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(offset));

        result.Cron.Should().Be(expected);
        result.NeedsAttention.Should().BeFalse();
    }

    [Theory]
    [InlineData(90, "0 0/1 * * * *")]
    [InlineData(7 * 60, "0 0/6 * * * *")]
    [InlineData(5 * 3600, "0 0 0/4 * * *")]
    public void Interval_ThatCronCannotRepeat_IsApproximatedAndFlagged(int seconds, string expected)
    {
        var result = CronConversion.FromInterval(TimeSpan.FromSeconds(seconds), TimeSpan.Zero);

        result.Cron.Should().Be(expected);
        result.NeedsAttention.Should().BeTrue();
    }

    [Fact]
    public void Interval_OfZero_IsUnsupported() => CronConversion.FromInterval(TimeSpan.Zero, TimeSpan.Zero).Ok.Should().BeFalse();

    [Theory]
    [InlineData("1h30m", 5400)]
    [InlineData("3600s", 3600)]
    [InlineData("PT10M", 600)]
    [InlineData("2d", 172800)]
    [InlineData("500ms", 0.5)]
    public void Durations_OfGoIsoAndProtobuf_AreRead(string text, double seconds)
    {
        CronConversion.TryParseGoDuration(text, out var span).Should().BeTrue();
        span.TotalSeconds.Should().Be(seconds);
    }

    [Theory]
    [InlineData("")]
    [InlineData("soon")]
    [InlineData("10 minutes")]
    public void Durations_Unreadable_AreRejected(string text) => CronConversion.TryParseGoDuration(text, out _).Should().BeFalse();

    #endregion

    #region Time zones and DST

    [Theory]
    [InlineData("Turkey Standard Time", "Europe/Istanbul")]
    [InlineData("W. Europe Standard Time", "Europe/Berlin")]
    [InlineData("Eastern Standard Time", "America/New_York")]
    [InlineData("Europe/Istanbul", "Europe/Istanbul")]
    [InlineData("UTC", "UTC")]
    [InlineData("Etc/UTC", "UTC")]
    [InlineData("GMT", "UTC")]
    public void TimeZones_WindowsAndIana_BecomeIana(string zone, string expected) => CronConversion.NormalizeTimeZone(zone).Should().Be(expected);

    [Theory]
    [InlineData("Mars/Olympus")]
    [InlineData("")]
    [InlineData(null)]
    public void TimeZones_Unknown_AreNull(string zone) => CronConversion.NormalizeTimeZone(zone).Should().BeNull();

    [Fact]
    public void Dst_ARunInsideTheSpringGap_IsSkippedThatDay()
    {
        // Europe/Berlin goes from 02:00 to 03:00 on 28 March 2027; "30 2 * * *" does not exist that night.
        var cron = CronConversion.FromUnix("30 2 * * *").Cron;
        var after = ZonedCron.GetNextOccurrence(cron, new DateTime(2027, 3, 27, 2, 0, 0, DateTimeKind.Utc), "Europe/Berlin");

        after.Should().Be(new DateTime(2027, 3, 29, 0, 30, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void Dst_ARunInTheRepeatedAutumnHour_RunsOnce()
    {
        // Europe/Berlin goes from 03:00 back to 02:00 on 31 October 2027.
        var cron = CronConversion.FromUnix("30 2 * * *").Cron;
        var first = ZonedCron.GetNextOccurrence(cron, new DateTime(2027, 10, 30, 12, 0, 0, DateTimeKind.Utc), "Europe/Berlin");
        var second = ZonedCron.GetNextOccurrence(cron, first!.Value, "Europe/Berlin");

        first.Should().Be(new DateTime(2027, 10, 31, 0, 30, 0, DateTimeKind.Utc));
        second.Should().Be(new DateTime(2027, 11, 1, 1, 30, 0, DateTimeKind.Utc));
    }

    #endregion

    #region Per source

    [Fact]
    public void Crontab_CronTzLine_AppliesToTheEntriesAfterIt()
    {
        var plan = Plan(ImportSource.Crontab, "0 1 * * * curl -s https://a.example.com\nCRON_TZ=Asia/Tokyo\n0 2 * * * curl -s https://b.example.com\n");

        plan.Items[0].Job.TimeZoneId.Should().Be("UTC");
        plan.Items[1].Job.TimeZoneId.Should().Be("Asia/Tokyo");
    }

    [Fact]
    public void Crontab_ReadsSystemCrontabsWithAUser()
    {
        var plan = Plan(ImportSource.Crontab, "17 * * * * root cd / && run-parts --report /etc/cron.hourly\n25 6 * * * root test -x /usr/sbin/anacron || ( cd / && run-parts --report /etc/cron.daily )\n");

        plan.Items.Should().HaveCount(2);
        plan.Items.Should().OnlyContain(i => i.Job.Cron != null && !i.Name.Contains("root"));
    }

    [Fact]
    public void Kubernetes_TimeZoneField_WinsOverTheController()
    {
        var plan = Plan(ImportSource.Kubernetes, """
            apiVersion: batch/v1
            kind: CronJob
            metadata: { name: a }
            spec:
              schedule: "0 9 * * *"
              timeZone: Asia/Kolkata
              jobTemplate: { spec: { template: { spec: { containers: [ { name: c, image: curlimages/curl, args: ["curl", "https://x.example.com"] } ] } } } }
            """);

        plan.Items.Single().Job.TimeZoneId.Should().Be("Asia/Kolkata");
        plan.Items.Single().Job.Cron.Should().Be("0 0 9 * * *");
    }

    [Fact]
    public void Kestra_WithSeconds_KeepsTheSecondsField()
    {
        var plan = Plan(ImportSource.Kestra, """
            id: f
            namespace: n
            tasks: [ { id: t, type: io.kestra.plugin.core.log.Log, message: hi } ]
            triggers:
              - id: s
                type: io.kestra.plugin.core.trigger.Schedule
                cron: "*/30 * * * * *"
                withSeconds: true
            """);

        plan.Items.Single().Workflow.Cron.Should().Be("*/30 * * * * *");
    }

    [Theory]
    [InlineData("""{"field":"cronExpression","expression":"0 8 * * 1"}""", "0 0 8 * * 1")]
    [InlineData("""{"field":"minutes","minutesInterval":15}""", "0 0/15 * * * *")]
    [InlineData("""{"field":"hours","hoursInterval":3,"triggerAtMinute":10}""", "0 10 */3 * * *")]
    [InlineData("""{"field":"days","triggerAtHour":7}""", "0 0 7 * * *")]
    [InlineData("""{"field":"weeks","triggerAtDay":[1,3],"triggerAtHour":9}""", "0 0 9 * * 1,3")]
    [InlineData("""{"field":"months","triggerAtDayOfMonth":5,"triggerAtHour":4}""", "0 0 4 5 * *")]
    [InlineData("""{"field":"seconds","secondsInterval":20}""", "0/20 * * * * *")]
    [InlineData("""{}""", "0 0 0 * * *")]
    public void N8n_ScheduleRules_BecomeCron(string rule, string expected)
    {
        var workflow = new JsonObject
        {
            ["id"] = "w1",
            ["name"] = "w",
            ["nodes"] = JsonNode.Parse($$"""
                [
                  { "id": "1", "name": "S", "type": "n8n-nodes-base.scheduleTrigger", "typeVersion": 1.2, "position": [0,0], "parameters": { "rule": { "interval": [ {{rule}} ] } } },
                  { "id": "2", "name": "N", "type": "n8n-nodes-base.noOp", "typeVersion": 1, "position": [200,0], "parameters": {} }
                ]
                """),
            ["connections"] = JsonNode.Parse("""{ "S": { "main": [[{ "node": "N", "type": "main", "index": 0 }]] } }"""),
        };

        var plan = Plan(ImportSource.N8n, workflow.ToJsonString());

        plan.Items.Single().Workflow.Cron.Should().Be(expected);
    }

    [Fact]
    public void Hangfire_SixFieldCron_KeepsItsSeconds()
    {
        var plan = Plan(ImportSource.Hangfire, """[{"Id":"a","Cron":"*/20 * * * * *","Job":{"Type":"A.B, A","Method":"Run","ParameterTypes":"[]","Arguments":"[]"}}]""");

        plan.Items.Single().Job.Cron.Should().Be("*/20 * * * * *");
    }

    [Fact]
    public void Temporal_StructuredCalendarWithSteps_IsConverted()
    {
        var plan = Plan(ImportSource.Temporal, """
            {"scheduleId":"s","schedule":{"spec":{"structuredCalendar":[{"minute":[{"start":0,"end":45,"step":15}],"hour":[{"start":8,"end":18}],"dayOfWeek":[{"start":1,"end":5}]}]},
             "action":{"startWorkflow":{"workflowType":{"name":"W"},"taskQueue":{"name":"q"}}}}}
            """);

        plan.Items.Single().Job.Cron.Should().Be("0 0-45/15 8-18 * * 1-5");
    }

    [Fact]
    public void Temporal_EveryMacro_IsAnInterval()
    {
        var plan = Plan(ImportSource.Temporal, """{"scheduleId":"s","info":{"spec":{"cronString":["@every 2h"]},"workflowType":{"name":"W"}}}""");

        plan.Items.Single().Job.Cron.Should().Be("0 0 0/2 * * *");
    }

    private static ImportPlan Plan(ImportSource source, string content) => ImportPlanner.Plan(source, [new ImportFile { Name = "input", Content = content }], new ImportOptions(), _environment);

    #endregion
}
