using FileTransferWorker.Jobs;
using FileTransferWorker.Services;
using FluentAssertions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;

namespace Milvaion.UnitTests.WorkerTests.FileTransferWorkerTests;

[Trait("Worker Unit Tests", "FileTransferWorker glob matching, path joining and overwrite policy.")]
public class PathAndPolicyTests
{
    #region Glob

    [Theory]
    [InlineData("*.csv", "a.csv", true)]
    [InlineData("*.csv", "sub/deep/a.csv", true)]
    [InlineData("*.csv", "a.csv.bak", false)]
    [InlineData("*.csv", "a.CSV", false)]
    [InlineData("report-??.txt", "report-01.txt", true)]
    [InlineData("report-??.txt", "report-1.txt", false)]
    [InlineData("*.{csv,txt}", "a.txt", true)]
    [InlineData("*.{csv,txt}", "a.json", false)]
    [InlineData("[ab]*.log", "b1.log", true)]
    [InlineData("[ab]*.log", "c1.log", false)]
    [InlineData("[!ab]*.log", "c1.log", true)]
    [InlineData("[!ab]*.log", "a1.log", false)]
    [InlineData("[0-9]*", "7days", true)]
    [InlineData("in/*.csv", "in/a.csv", true)]
    [InlineData("in/*.csv", "in/sub/a.csv", false)]
    [InlineData("in/**/*.csv", "in/a.csv", true)]
    [InlineData("in/**/*.csv", "in/x/y/a.csv", true)]
    [InlineData("**/*.csv", "a.csv", true)]
    [InlineData("**/*.csv", "x/a.csv", true)]
    [InlineData("**", "x/y/z", true)]
    [InlineData("a.b", "aXb", false)]
    [InlineData("file(1).txt", "file(1).txt", true)]
    [InlineData("data[", "data[", true)]
    [InlineData("{a,b", "{a,b", true)]
    public void Glob_ShouldMatch(string pattern, string path, bool expected) => GlobMatcher.IsMatch(pattern, path).Should().Be(expected);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Glob_EmptyPattern_ShouldMatchEverything(string pattern)
    {
        var matcher = new GlobMatcher(pattern);

        matcher.Pattern.Should().BeNull();
        matcher.IsMatch("any/thing.bin").Should().BeTrue();
    }

    [Fact]
    public void Glob_IgnoreCase_ShouldMatchOtherCase() => GlobMatcher.IsMatch("*.csv", "A.CSV", ignoreCase: true).Should().BeTrue();

    [Fact]
    public void Glob_ShouldAcceptBackslashesAndLeadingSlash()
    {
        GlobMatcher.IsMatch("/in/*.csv", "in\\a.csv").Should().BeTrue();
        GlobMatcher.IsMatch("in\\*.csv", "/in/a.csv").Should().BeTrue();
    }

    [Fact]
    public void Glob_NestedBraces_ShouldExpand()
    {
        GlobMatcher.IsMatch("*.{tar.{gz,bz2},zip}", "x.tar.bz2").Should().BeTrue();
        GlobMatcher.IsMatch("*.{tar.{gz,bz2},zip}", "x.tar").Should().BeFalse();
    }

    #endregion

    #region RemotePath

    [Theory]
    [InlineData(null, "/")]
    [InlineData("", "/")]
    [InlineData("/", "/")]
    [InlineData("a/b", "/a/b")]
    [InlineData("/a//b/./c/", "/a/b/c")]
    [InlineData("a\\b\\c", "/a/b/c")]
    [InlineData("/a/b/../c", "/a/c")]
    public void Normalize_ShouldProduceRootedForm(string input, string expected) => RemotePath.Normalize(input).Should().Be(expected);

    [Theory]
    [InlineData("..")]
    [InlineData("/../etc/passwd")]
    [InlineData("a/../../b")]
    [InlineData("a\0b")]
    public void Normalize_ShouldRefusePathsAboveTheRootOrWithControlCharacters(string input)
        => ((Action)(() => RemotePath.Normalize(input))).Should().Throw<PermanentJobException>();

    [Theory]
    [InlineData("/data/in", "x.csv", "/data/in/x.csv")]
    [InlineData("/data/in", "/x.csv", "/data/in/x.csv")]
    [InlineData("/data/in", "", "/data/in")]
    [InlineData("/data/in", "sub/../y.csv", "/data/in/y.csv")]
    [InlineData("/", "a/b", "/a/b")]
    [InlineData("", "a", "/a")]
    public void Combine_ShouldStayBelowTheBasePath(string basePath, string relative, string expected)
        => RemotePath.Combine(basePath, relative).Should().Be(expected);

    [Theory]
    [InlineData("/data/in", "../out/x")]
    [InlineData("/data/in", "/../../etc")]
    [InlineData("/data/in", "a/../../b")]
    public void Combine_ShouldRefuseLeavingTheBasePath(string basePath, string relative)
        => ((Action)(() => RemotePath.Combine(basePath, relative))).Should().Throw<PermanentJobException>();

    [Fact]
    public void GetRelative_ParentAndFileName_ShouldWork()
    {
        RemotePath.GetRelative("/data", "/data/in/a.csv").Should().Be("in/a.csv");
        RemotePath.GetRelative("/", "/a.csv").Should().Be("a.csv");
        RemotePath.GetRelative("/data", "/data").Should().Be("");
        ((Action)(() => RemotePath.GetRelative("/data", "/database/x"))).Should().Throw<ArgumentException>();

        RemotePath.GetParent("/a/b/c.txt").Should().Be("/a/b");
        RemotePath.GetParent("/a").Should().Be("/");
        RemotePath.GetParent("/").Should().Be("/");

        RemotePath.GetFileName("/a/b/c.txt").Should().Be("c.txt");
        RemotePath.GetFileName("c.txt").Should().Be("c.txt");
        RemotePath.GetFileName("/a/b/").Should().Be("b");

        RemotePath.EndsWithSeparator("out/").Should().BeTrue();
        RemotePath.EndsWithSeparator("out").Should().BeFalse();
    }

    #endregion

    #region OverwriteDecider

    private static readonly DateTimeOffset _older = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _newer = _older.AddDays(1);

    private static RemoteEntry File(long size, DateTimeOffset? modified, string path = "/x.csv") => new("x.csv", path, false, size, modified);

    [Theory]
    [InlineData(OverwritePolicy.Overwrite)]
    [InlineData(OverwritePolicy.Skip)]
    [InlineData(OverwritePolicy.Fail)]
    [InlineData(OverwritePolicy.IfNewer)]
    [InlineData(OverwritePolicy.IfSizeDiffers)]
    public void Decide_MissingTarget_ShouldAlwaysTransfer(OverwritePolicy policy)
        => OverwriteDecider.Decide(policy, File(1, _older), null, out _).Should().Be(TransferDecision.Transfer);

    [Fact]
    public void Decide_ExistingTarget_ShouldFollowThePolicy()
    {
        var source = File(10, _newer);
        var target = File(10, _older);

        OverwriteDecider.Decide(OverwritePolicy.Overwrite, source, target, out _).Should().Be(TransferDecision.Transfer);
        OverwriteDecider.Decide(OverwritePolicy.Skip, source, target, out var skipReason).Should().Be(TransferDecision.Skip);
        skipReason.Should().NotBeNullOrEmpty();
        OverwriteDecider.Decide(OverwritePolicy.Fail, source, target, out var failReason).Should().Be(TransferDecision.Fail);
        failReason.Should().Contain("/x.csv");
    }

    [Fact]
    public void Decide_IfNewer_ShouldCompareTimesAndTransferWhenUnknown()
    {
        OverwriteDecider.Decide(OverwritePolicy.IfNewer, File(1, _newer), File(1, _older), out _).Should().Be(TransferDecision.Transfer);
        OverwriteDecider.Decide(OverwritePolicy.IfNewer, File(1, _older), File(1, _newer), out _).Should().Be(TransferDecision.Skip);
        OverwriteDecider.Decide(OverwritePolicy.IfNewer, File(1, _older), File(1, _older), out _).Should().Be(TransferDecision.Skip);
        OverwriteDecider.Decide(OverwritePolicy.IfNewer, File(1, null), File(1, _newer), out _).Should().Be(TransferDecision.Transfer);
        OverwriteDecider.Decide(OverwritePolicy.IfNewer, File(1, _older), File(1, null), out _).Should().Be(TransferDecision.Transfer);
    }

    [Fact]
    public void Decide_IfSizeDiffers_ShouldCompareSizes()
    {
        OverwriteDecider.Decide(OverwritePolicy.IfSizeDiffers, File(5, _older), File(6, _newer), out _).Should().Be(TransferDecision.Transfer);
        OverwriteDecider.Decide(OverwritePolicy.IfSizeDiffers, File(5, _newer), File(5, _older), out _).Should().Be(TransferDecision.Skip);
    }

    [Theory]
    [InlineData(OverwritePolicy.Overwrite)]
    [InlineData(OverwritePolicy.Skip)]
    [InlineData(OverwritePolicy.IfNewer)]
    public void Decide_TargetIsAFolder_ShouldFail(OverwritePolicy policy)
        => OverwriteDecider.Decide(policy, File(1, _newer), new RemoteEntry("x.csv", "/x.csv", true, 0, _older), out _).Should().Be(TransferDecision.Fail);

    #endregion
}
