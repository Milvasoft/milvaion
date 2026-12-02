using FluentAssertions;
using Milvaion.Application.Workflows;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

public class MappedSecretGuardTests
{
    [Theory]
    [InlineData("\"{{secret:stolen}}\"")]
    [InlineData("\"{{ secret:vault:apps/mail#stolen }}\"")]
    [InlineData("\"Bearer {{secret:stolen}}!\"")]
    [InlineData("\"\\u007b\\u007bsecret:stolen\\u007d\\u007d\"")]
    [InlineData("{\"deep\":[1,{\"x\":\"{{secret:stolen}}\"}]}")]
    [InlineData("{\"deep\":{\"{{secret:stolen}}\":1}}")]
    public void MappedValue_WithAReference_ShouldFailWithoutEchoingIt(string value)
    {
        var act = () => MappedSecretGuard.CheckValue(JsonNode.Parse(value), "step:x");

        act.Should().Throw<FormatException>().Which.Message.Should().NotContain("stolen");
    }

    [Theory]
    [InlineData("\"secret:db\"")]
    [InlineData("\"{{secret:}}\"")]
    [InlineData("\"{{ name }}\"")]
    [InlineData("{\"a\":[1,true,null]}")]
    public void MappedValue_WithoutAReference_ShouldPass(string value)
    {
        var act = () => MappedSecretGuard.CheckValue(JsonNode.Parse(value), "step:x");

        act.Should().NotThrow();
    }

    [Theory]
    [InlineData("{\"a\":\"{{secret:\"}", "{\"a\":\"{{secret:stolen}}\"}")]
    [InlineData("{\"a\":\"{{secret:db}}\"}", "{\"a\":\"{{secret:db}}{{secret:stolen}}\"}")]
    public void JobData_WithANewReference_ShouldFail(string before, string after)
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
}
