using FluentAssertions;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using ScriptWorker.Jobs;
using System.Text.Json;

namespace Milvaion.UnitTests.WorkerSdkTests;

[Trait("SDK Worker Unit Tests", "Text fields of job data take any JSON value.")]
public class TextOrJsonConverterTests
{
    [Fact]
    public void ScriptJobData_ShouldTakeAnArrayAsTheContentOfAnInputFile()
    {
        // As a workflow writes it when the file's content is {{ steps.read_file.result.rows }}.
        const string jobData = """{"language":"CSharp","code":"x","inputFiles":{"rows.json":[{"name":"Ada","city":"Konya"}],"count.txt":3,"ok.txt":true,"plain.txt":"hi"},"environment":{"LIMIT":10}}""";

        var data = JsonSerializer.Deserialize<ScriptJobData>(jobData, ConstantJsonOptions.JobData);

        data.InputFiles["rows.json"].Should().Be("""[{"name":"Ada","city":"Konya"}]""");
        data.InputFiles["count.txt"].Should().Be("3");
        data.InputFiles["ok.txt"].Should().Be("true");
        data.InputFiles["plain.txt"].Should().Be("hi");
        data.Environment["LIMIT"].Should().Be("10");
    }

    [Fact]
    public void TextField_ShouldStayNull_WhenNullIsSent()
    {
        var data = JsonSerializer.Deserialize<ScriptJobData>("""{"code":null}""", ConstantJsonOptions.JobData);

        data.Code.Should().BeNull();
    }

    [Fact]
    public void TextField_ShouldBeWrittenAsAString()
    {
        JsonSerializer.Serialize(new { Code = "a\"b" }, ConstantJsonOptions.JobData).Should().Contain("\"a\\u0022b\"");
    }
}
