using FluentAssertions;
using Milvaion.Application.Workflows;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

public class MappedSecretGuardTests
{
    private static readonly Guid _a = Guid.CreateVersion7();

    [Theory]
    [InlineData("\"{{secret:stolen}}\"")]
    [InlineData("\"{{ secret:vault:apps/mail#stolen }}\"")]
    [InlineData("\"Bearer {{secret:stolen}}!\"")]
    [InlineData("\"\\u007b\\u007bsecret:stolen\\u007d\\u007d\"")]
    [InlineData("{\"deep\":[1,{\"x\":\"{{secret:stolen}}\"}]}")]
    [InlineData("{\"deep\":{\"{{secret:stolen}}\":1}}")]
    public void MappedValue_WithAReference_ShouldFailWithoutEchoingIt(string value)
    {
        var byPath = () => Apply("{}", "{\"ID:x\":\"v\"}", $"{{\"x\":{value}}}");
        var whole = () => Apply("{}", "{\"ID:*\":\"v\"}", $"{{\"x\":{value}}}");
        var withoutStepId = () => Apply("{}", "{\"x\":\"v\"}", $"{{\"x\":{value}}}");

        foreach (var act in new[] { byPath, whole, withoutStepId })
            act.Should().Throw<FormatException>().Which.Message.Should().NotContain("stolen");
    }

    [Fact]
    public void MappedPlainTextResult_WithAReference_ShouldFail()
    {
        var act = () => Apply("{}", "{\"ID:*\":\"v\"}", "token {{secret:stolen}}");

        act.Should().Throw<FormatException>().Which.Message.Should().NotContain("stolen");
    }

    [Fact]
    public void MappedValue_WithAReferenceTheJobDataAlsoHas_ShouldFail()
    {
        var act = () => Apply("{\"own\":\"{{secret:db}}\"}", "{\"ID:x\":\"v\"}", "{\"x\":\"{{secret:db}}\"}");

        act.Should().Throw<FormatException>();
    }

    [Fact]
    public void MappingTarget_WithAReference_ShouldFail()
    {
        var act = () => Apply("{}", "{\"ID:x\":\"{{secret:stolen}}\"}", "{\"x\":1}");

        act.Should().Throw<FormatException>().Which.Message.Should().NotContain("stolen");
    }

    [Theory]
    [InlineData("{\"own\":\"{{secret:db}}\",\"url\":\"https://{{ secret:user }}@host\"}")]
    [InlineData("{\"own\":\"\\u007b\\u007bsecret:db}}\"}")]
    public void ReferencesInTheJobData_ShouldStay(string jobData)
    {
        var result = JsonNode.Parse(Apply(jobData, "{\"ID:x\":\"v\"}", "{\"x\":\"plain\"}"));

        result["own"].GetValue<string>().Should().Be("{{secret:db}}");
        result["v"].GetValue<string>().Should().Be("plain");
    }

    [Theory]
    [InlineData("{\"x\":\"secret:db\"}")]
    [InlineData("{\"x\":\"{{secret:}}\"}")]
    [InlineData("{\"x\":\"{{ name }}\"}")]
    public void MappedValue_WithoutAReference_ShouldPass(string result)
    {
        var act = () => Apply("{}", "{\"ID:x\":\"v\"}", result);

        act.Should().NotThrow();
    }

    [Theory]
    [InlineData("{\"a\":\"{{secret:\"}", "{\"a\":\"{{secret:stolen}}\"}")]
    [InlineData("{\"a\":\"{{secret:db}}\"}", "{\"a\":\"{{secret:db}}{{secret:stolen}}\"}")]
    public void JobData_WithAnAssembledReference_ShouldFail(string before, string after)
    {
        var act = () => MappedSecretGuard.CheckJobData(before, after);

        act.Should().Throw<FormatException>().Which.Message.Should().NotContain("stolen");
    }

    [Fact]
    public void JobData_WithTheSameOrFewerReferences_ShouldPass()
    {
        var act = () =>
        {
            MappedSecretGuard.CheckJobData("{\"a\":\"{{secret:a}}{{secret:b}}\"}", "{\"a\":\"{{secret:b}}\"}");
            MappedSecretGuard.CheckJobData("{}", "{}");
        };

        act.Should().NotThrow();
    }

    private static string Apply(string jobData, string mappings, string result)
        => StepDataMapping.Apply(jobData, mappings.Replace("ID", _a.ToString()), [_a], new Dictionary<Guid, JobOccurrence> { [_a] = new() { StepStatus = WorkflowStepStatus.Completed, Result = result } });
}
