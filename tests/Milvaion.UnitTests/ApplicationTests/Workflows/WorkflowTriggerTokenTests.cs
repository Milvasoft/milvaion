using FluentAssertions;
using Milvaion.Application.Features.Workflows.TriggerWorkflow;
using Milvaion.Application.Features.Workflows.WorkflowTriggers;
using Milvasoft.Interception.Interceptors.Logging;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

public class WorkflowTriggerTokenTests
{
    private static readonly DateTimeOffset _now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    private static readonly byte[] _body = Encoding.UTF8.GetBytes("""{"a":1}""");

    [Fact]
    public void Create_ShouldGiveRandomTokensSafeInAUrl()
    {
        var tokens = Enumerable.Range(0, 100).Select(_ => WorkflowTriggerToken.Create()).ToList();

        tokens.Should().OnlyHaveUniqueItems().And.OnlyContain(t => t.Length == 43 && t.All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_'));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(-300, true)]
    [InlineData(300, true)]
    [InlineData(-301, false)]
    [InlineData(301, false)]
    public void Signature_ShouldBeValidOnlyNearItsTimestamp(int offset, bool valid)
    {
        var timestamp = $"{_now.ToUnixTimeSeconds() + offset}";

        WorkflowTriggerToken.IsValidSignature("key", timestamp, Sign("key", timestamp), _body, _now).Should().Be(valid);
    }

    [Fact]
    public void Signature_ThatIsWrongOrMalformed_ShouldNotBeValid()
    {
        var timestamp = $"{_now.ToUnixTimeSeconds()}";
        var signature = Sign("key", timestamp);

        foreach (var (key, time, sent) in new[] { ("other", timestamp, signature), ("", timestamp, Sign("", timestamp)), (null, timestamp, signature), ("key", "", signature), ("key", "-1", signature), ("key", "abc", signature), ("key", timestamp, null), ("key", timestamp, ""), ("key", timestamp, "sha256="), ("key", timestamp, signature[7..]), ("key", timestamp, signature[..^2]), ("key", timestamp, signature[..^2] + "zz"), ("key", timestamp, signature + "00") })
            WorkflowTriggerToken.IsValidSignature(key, time, sent, _body, _now).Should().BeFalse($"{key} {time} {sent}");
    }

    /// <summary>The log interceptor writes the arguments of the trigger handler.</summary>
    [Theory]
    [InlineData(nameof(TriggerWorkflowCommand.Input))]
    [InlineData(nameof(TriggerWorkflowCommand.StepJobData))]
    public void RunData_ShouldBeMaskedInLogs(string property) => typeof(TriggerWorkflowCommand).GetProperty(property).GetCustomAttribute<LogMaskedAttribute>().Should().NotBeNull();

    private static string Sign(string key, string timestamp) => "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes($"{timestamp}.").Concat(_body).ToArray()));
}
