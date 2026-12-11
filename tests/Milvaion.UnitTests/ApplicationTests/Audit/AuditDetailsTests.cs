using FluentAssertions;
using Milvaion.Application.Audit;
using Milvaion.Domain.Enums;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Audit;

[Trait("Application Unit Tests", "Audit details: secrets are masked, sizes are capped, targets are found.")]
public class AuditDetailsTests
{
    private sealed record Nested(string Name, string ClientSecret);

    private sealed record Request(int Id, string Name, string Password, string ApiKey, string WebhookUrl, Nested Inner, string JobData, List<int> Numbers);

    [Theory]
    [InlineData("Password", true)]
    [InlineData("smtp_password", true)]
    [InlineData("BotToken", true)]
    [InlineData("ApiKey", true)]
    [InlineData("connectionString", true)]
    [InlineData("WebhookUrl", true)]
    [InlineData("Name", false)]
    [InlineData("Description", false)]
    [InlineData("CronExpression", false)]
    public void IsSecretName_ShouldTellSecretsByTheirName(string name, bool secret) => AuditDetails.IsSecretName(name).Should().Be(secret);

    [Fact]
    public void Build_ShouldMaskSecrets_AtAnyDepth_AndInsideJsonStrings()
    {
        var request = new Request(7, "nightly", "hunter2", "mk_live_x", "https://hooks.slack.com/T/B/C", new Nested("inner", "shh"),
                                  """{"host":"db","password":"p@ss","nested":{"token":"t"}}""", [1, 2, 3]);

        var json = AuditDetails.Build(request, null);

        json.Should().NotContain("hunter2").And.NotContain("mk_live_x").And.NotContain("hooks.slack.com").And.NotContain("shh").And.NotContain("p@ss");

        var node = JsonNode.Parse(json)!["request"]!;

        node["Name"]!.GetValue<string>().Should().Be("nightly");
        node["Password"]!.GetValue<string>().Should().Be(AuditDetails.Mask);
        node["Inner"]!["ClientSecret"]!.GetValue<string>().Should().Be(AuditDetails.Mask);
        node["JobData"]!["host"]!.GetValue<string>().Should().Be("db");
        node["JobData"]!["nested"]!["token"]!.GetValue<string>().Should().Be(AuditDetails.Mask);
    }

    [Fact]
    public void Build_ShouldKeepTheReason_AndCapTheSize()
    {
        var json = AuditDetails.Build(new { Text = new string('x', 400), Items = Enumerable.Range(0, 200).Select(i => new string('y', 400)).ToList() }, "Not found.");

        System.Text.Encoding.UTF8.GetByteCount(json).Should().BeLessThanOrEqualTo(AuditDetails.MaxBytes);
        JsonNode.Parse(json)!["reason"]!.GetValue<string>().Should().Be("Not found.");
    }

    [Fact]
    public void Build_ShouldGiveNull_WhenThereIsNothingToWrite() => AuditDetails.Build(null, " ").Should().BeNull();

    [Theory]
    [InlineData(UserActivity.CreateScheduledJob, "ScheduledJob")]
    [InlineData(UserActivity.DeleteNotificationChannel, "NotificationChannel")]
    [InlineData(UserActivity.PushToGit, "Git")]
    [InlineData(UserActivity.PullFromGit, "Git")]
    [InlineData(UserActivity.UpdateLanguages, "Languages")]
    public void TypeOf_ShouldTakeTheRecordKindFromTheActivity(UserActivity activity, string type) => AuditTargets.TypeOf(activity).Should().Be(type);

    [Fact]
    public void IdOf_ShouldPreferTheCreatedId_ThenTheRequestId()
    {
        var created = Guid.NewGuid();

        AuditTargets.IdOf(new { Name = "x" }, created).Should().Be(created.ToString());
        AuditTargets.IdOf(new { Id = 42, ProjectId = 3 }, null).Should().Be("42");
        AuditTargets.IdOf(new { ProjectId = 3, JobId = Guid.Empty, WorkflowId = 9 }, null).Should().Be("9");
        AuditTargets.IdOf(new { JobIds = new List<int> { 1, 2 } }, null).Should().Be("1,2");
        AuditTargets.IdOf(new { DeviceId = "phone" }, true).Should().BeNull();
    }
}
