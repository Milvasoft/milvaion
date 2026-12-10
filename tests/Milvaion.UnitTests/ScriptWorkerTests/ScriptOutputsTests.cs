using FluentAssertions;
using ScriptWorker.Services;
using System.Text;

namespace Milvaion.UnitTests.ScriptWorkerTests;

[Trait("Worker Unit Tests", "ScriptWorker output parsing.")]
public class ScriptOutputsTests
{
    [Fact]
    public void TryCaptureLine_ShouldTakeKeysOfMarkerLine()
    {
        var outputs = new ScriptOutputs(1024);

        var capture = outputs.TryCaptureLine("::milvaion-output::{\"count\": 3, \"name\": \"orders\", \"tags\": [\"a\"]}");

        capture.Status.Should().Be(OutputCaptureStatus.Captured);
        capture.Keys.Should().Equal("count", "name", "tags");
        outputs.Values["count"].GetInt32().Should().Be(3);
        outputs.Values["name"].GetString().Should().Be("orders");
        outputs.Values["tags"][0].GetString().Should().Be("a");
    }

    [Fact]
    public void TryCaptureLine_ShouldUnderstandKestraOutputLines()
    {
        var outputs = new ScriptOutputs(1024);

        var capture = outputs.TryCaptureLine("  ::{\"outputs\":{\"rows\":10}}::  ");

        capture.Status.Should().Be(OutputCaptureStatus.Captured);
        outputs.Values["rows"].GetInt32().Should().Be(10);
    }

    [Theory]
    [InlineData("hello world")]
    [InlineData("::not-an-output::{}")]
    [InlineData("::{\"other\":1}::")]
    [InlineData("")]
    public void TryCaptureLine_ShouldLeaveOrdinaryLines(string line)
    {
        var outputs = new ScriptOutputs(1024);

        outputs.TryCaptureLine(line).Status.Should().Be(OutputCaptureStatus.NotOutput);
        outputs.Values.Should().BeEmpty();
    }

    [Theory]
    [InlineData("::milvaion-output::not json")]
    [InlineData("::milvaion-output::[1,2]")]
    [InlineData("::milvaion-output::42")]
    public void TryCaptureLine_ShouldRejectInvalidOutputs(string line)
    {
        var outputs = new ScriptOutputs(1024);

        var capture = outputs.TryCaptureLine(line);

        capture.Status.Should().Be(OutputCaptureStatus.Invalid);
        capture.Error.Should().NotBeNullOrEmpty();
        outputs.Values.Should().BeEmpty();
    }

    [Fact]
    public void LaterValues_ShouldReplaceEarlierOnes_AndFileMergesOnTop()
    {
        var outputs = new ScriptOutputs(1024);

        outputs.TryCaptureLine("::milvaion-output::{\"a\": 1, \"b\": 1}");
        outputs.TryCaptureLine("::milvaion-output::{\"a\": 2}");
        outputs.CaptureFile("{\"b\": \"file\", \"c\": true}").Status.Should().Be(OutputCaptureStatus.Captured);

        outputs.Values["a"].GetInt32().Should().Be(2);
        outputs.Values["b"].GetString().Should().Be("file");
        outputs.Values["c"].GetBoolean().Should().BeTrue();
    }

    [Fact]
    public void Capture_ShouldRefuseOutputsPastTheLimit_AndKeepEarlierOnes()
    {
        var outputs = new ScriptOutputs(40);

        outputs.TryCaptureLine("::milvaion-output::{\"small\": 1}").Status.Should().Be(OutputCaptureStatus.Captured);

        var capture = outputs.TryCaptureLine("::milvaion-output::{\"big\": \"" + new string('x', 100) + "\"}");

        capture.Status.Should().Be(OutputCaptureStatus.TooLarge);
        outputs.Values.Keys.Should().Equal("small");
    }

    [Fact]
    public void Capture_ShouldCountReplacedKeysOnce()
    {
        var outputs = new ScriptOutputs(30);

        for (var i = 0; i < 20; i++)
            outputs.TryCaptureLine($"::milvaion-output::{{\"step\": {i}}}").Status.Should().Be(OutputCaptureStatus.Captured);

        outputs.Values["step"].GetInt32().Should().Be(19);
    }

    [Fact]
    public void CaptureFile_ShouldIgnoreEmptyContent()
    {
        var outputs = new ScriptOutputs(1024);

        outputs.CaptureFile("  ").Status.Should().Be(OutputCaptureStatus.Captured);
        outputs.Values.Should().BeEmpty();
    }

    [Fact]
    public void IsOutputLine_ShouldRecognizeBothFormats()
    {
        ScriptOutputs.IsOutputLine("::milvaion-output::{}").Should().BeTrue();
        ScriptOutputs.IsOutputLine("::{\"outputs\":{}}::").Should().BeTrue();
        ScriptOutputs.IsOutputLine("plain").Should().BeFalse();
    }

    [Fact]
    public void LineSplitter_ShouldJoinLinesAndCharactersSplitAcrossChunks()
    {
        var lines = new List<string>();
        var splitter = new LineSplitter(lines.Add);
        var bytes = Encoding.UTF8.GetBytes("first\r\nşeker ğ\nlast");

        // Feed one byte at a time, which splits the two-byte characters.
        for (var i = 0; i < bytes.Length; i++)
            splitter.Append(bytes, i, 1);

        splitter.Flush();

        lines.Should().Equal("first", "şeker ğ", "last");
    }
}
