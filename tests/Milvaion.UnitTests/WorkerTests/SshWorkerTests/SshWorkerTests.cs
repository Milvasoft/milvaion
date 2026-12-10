using FluentAssertions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using SshWorker.Jobs;
using SshWorker.Options;
using SshWorker.Services;
using System.Security.Cryptography;

namespace Milvaion.UnitTests.WorkerTests.SshWorkerTests;

[Trait("Worker Unit Tests", "SshWorker host keys, command scripts, targets and options.")]
public class SshWorkerTests
{
    private static readonly byte[] _hostKey = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];
    private static readonly string _sha256 = Convert.ToBase64String(SHA256.HashData(_hostKey)).TrimEnd('=');
    private static readonly byte[] _md5 = MD5.HashData(_hostKey);

    private static SshWorkerOptions Options(bool allowUnknown = false, bool allowInline = true, params string[] allowedHosts) => new()
    {
        AllowUnknownHostKeys = allowUnknown,
        AllowInlineConnections = allowInline,
        AllowedHosts = [.. allowedHosts],
        Connections = new()
        {
            ["Prod"] = new() { Host = "prod.internal", Port = 2222, Username = "deploy", PrivateKey = "KEY", HostKeyFingerprint = "SHA256:" + _sha256 },
        },
    };

    #region HostKeyVerifier

    [Fact]
    public void HostKey_ShouldMatchSha256WithOrWithoutPrefixAndPadding()
    {
        HostKeyVerifier.Matches("SHA256:" + _sha256, _sha256, _md5).Should().BeTrue();
        HostKeyVerifier.Matches(_sha256, _sha256, _md5).Should().BeTrue();
        HostKeyVerifier.Matches("sha256:" + _sha256 + "=", _sha256, _md5).Should().BeTrue();
        HostKeyVerifier.Matches("  SHA256:" + _sha256 + "  ", _sha256, _md5).Should().BeTrue();
    }

    [Fact]
    public void HostKey_ShouldMatchMd5InHexWithColonsOrPrefix()
    {
        var hex = string.Join(":", _md5.Select(b => b.ToString("x2")));

        HostKeyVerifier.Matches(hex, _sha256, _md5).Should().BeTrue();
        HostKeyVerifier.Matches("MD5:" + hex.ToUpperInvariant(), _sha256, _md5).Should().BeTrue();
        HostKeyVerifier.Matches(Convert.ToHexString(_md5), _sha256, _md5).Should().BeTrue();
    }

    [Fact]
    public void HostKey_ShouldRejectOtherKeysCaseChangesAndEmptyValues()
    {
        var other = Convert.ToBase64String(SHA256.HashData([9, 9, 9])).TrimEnd('=');

        HostKeyVerifier.Matches("SHA256:" + other, _sha256, _md5).Should().BeFalse();
        HostKeyVerifier.Matches("SHA256:" + SwapCase(_sha256), _sha256, _md5).Should().BeFalse();
        HostKeyVerifier.Matches("MD5:00:11:22:33:44:55:66:77:88:99:aa:bb:cc:dd:ee:ff", _sha256, _md5).Should().BeFalse();
        HostKeyVerifier.Matches("", _sha256, _md5).Should().BeFalse();
        HostKeyVerifier.Matches(null, _sha256, _md5).Should().BeFalse();
    }

    private static string SwapCase(string value) => new([.. value.Select(c => char.IsUpper(c) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c))]);

    [Fact]
    public void HostKey_FormatShouldLookLikeSshKeygen() => HostKeyVerifier.Format(_sha256 + "=").Should().Be("SHA256:" + _sha256);

    #endregion

    #region SshCommandScript

    [Fact]
    public void Script_WithoutEnvironmentOrDirectory_ShouldBeTheCommandItself()
        => SshCommandScript.Build("ls -la", null, null).Should().Be("ls -la");

    [Fact]
    public void Script_ShouldExportQuotedValuesAndChangeDirectory()
    {
        var script = SshCommandScript.Build("echo $NAME; pwd", new Dictionary<string, string> { ["NAME"] = "it's $(rm -rf /)", ["EMPTY"] = null }, "/srv/my app");

        script.Should().Be("export NAME='it'\\''s $(rm -rf /)'; export EMPTY=''; cd '/srv/my app' && { echo $NAME; pwd\n}");
    }

    [Theory]
    [InlineData("1ABC")]
    [InlineData("A-B")]
    [InlineData("A B")]
    [InlineData("X;rm")]
    [InlineData("")]
    public void Script_ShouldRefuseInvalidVariableNames(string name)
    {
        var act = () => SshCommandScript.Build("true", new Dictionary<string, string> { [name] = "v" }, null);

        act.Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void Quote_ShouldWrapInSingleQuotes() => SshCommandScript.Quote("a'b").Should().Be("'a'\\''b'");

    [Fact]
    public void OutputTail_ShouldKeepTheEndAndReportTruncation()
    {
        var tail = new OutputTail(10);

        tail.AppendLine("first line");
        tail.AppendLine("second");

        tail.ToString().Should().Be("ine\nsecond");
        tail.Truncated.Should().BeTrue();

        var small = new OutputTail(100);
        small.AppendLine("a");
        small.AppendLine("b");
        small.ToString().Should().Be("a\nb");
        small.Truncated.Should().BeFalse();
    }

    #endregion

    #region SshTargetResolver

    [Fact]
    public void Resolve_NamedConnection_ShouldUseItsSettingsCaseInsensitively()
    {
        var target = SshTargetResolver.Resolve(new SshCommandJobData { Connection = "prod", Commands = ["uptime"] }, Options());

        target.Host.Should().Be("prod.internal");
        target.Port.Should().Be(2222);
        target.Username.Should().Be("deploy");
        target.ConnectionName.Should().Be("Prod");
    }

    [Theory]
    [InlineData("evil.example.com", null, null)]
    [InlineData(null, "root", null)]
    [InlineData(null, null, "SHA256:x")]
    public void Resolve_NamedConnectionWithInlineTarget_ShouldBeRefused(string host, string user, string fingerprint)
    {
        var act = () => SshTargetResolver.Resolve(new SshCommandJobData { Connection = "Prod", Host = host, Username = user, HostKeyFingerprint = fingerprint }, Options());

        act.Should().Throw<PermanentJobException>().WithMessage("*one or the other*");
    }

    [Fact]
    public void Resolve_UnknownConnection_ShouldNameTheAvailableOnes()
    {
        var act = () => SshTargetResolver.Resolve(new SshCommandJobData { Connection = "Staging" }, Options());

        act.Should().Throw<PermanentJobException>().WithMessage("*Staging*Prod*");
    }

    [Fact]
    public void Resolve_Inline_ShouldNeedHostUserAndACredential()
    {
        var options = Options();

        ((Action)(() => SshTargetResolver.Resolve(new SshCommandJobData { Username = "u", Password = "p" }, options))).Should().Throw<PermanentJobException>().WithMessage("Host*");
        ((Action)(() => SshTargetResolver.Resolve(new SshCommandJobData { Host = "h", Password = "p" }, options))).Should().Throw<PermanentJobException>().WithMessage("Username*");
        ((Action)(() => SshTargetResolver.Resolve(new SshCommandJobData { Host = "h", Username = "u" }, options))).Should().Throw<PermanentJobException>().WithMessage("*password or a private key*");
        ((Action)(() => SshTargetResolver.Resolve(new SshCommandJobData { Host = "h", Username = "u", Password = "p", Port = 70000 }, options))).Should().Throw<PermanentJobException>();

        var target = SshTargetResolver.Resolve(new SshCommandJobData { Host = " h ", Username = "u", PrivateKey = "k", PrivateKeyPassphrase = "pp" }, options);

        target.Host.Should().Be("h");
        target.Port.Should().Be(22);
        target.ConnectionName.Should().BeNull();
    }

    [Fact]
    public void Resolve_Inline_ShouldBeRefusedWhenTheWorkerAllowsOnlyConnections()
    {
        var act = () => SshTargetResolver.Resolve(new SshCommandJobData { Host = "h", Username = "u", Password = "p" }, Options(allowInline: false));

        act.Should().Throw<PermanentJobException>().WithMessage("*AllowInlineConnections*");
    }

    [Theory]
    [InlineData("web1.example.internal", true)]
    [InlineData("WEB1.EXAMPLE.INTERNAL", true)]
    [InlineData("10.0.4.17", true)]
    [InlineData("example.internal.evil.com", false)]
    [InlineData("10.0.5.1", false)]
    public void IsHostAllowed_ShouldMatchWildcards(string host, bool allowed)
        => SshTargetResolver.IsHostAllowed(host, ["*.example.internal", "10.0.4.*"]).Should().Be(allowed);

    [Fact]
    public void IsHostAllowed_EmptyList_ShouldAllowEverything() => SshTargetResolver.IsHostAllowed("anything", []).Should().BeTrue();

    [Fact]
    public void Resolve_Inline_ShouldCheckAllowedHosts()
    {
        var act = () => SshTargetResolver.Resolve(new SshCommandJobData { Host = "other.com", Username = "u", Password = "p" }, Options(false, true, "*.example.internal"));

        act.Should().Throw<PermanentJobException>().WithMessage("*AllowedHosts*");
    }

    [Fact]
    public void HostKeyPolicy_ShouldNeedAFingerprintUnlessUnknownKeysAreAllowed()
    {
        var target = new SshTarget("h", 22, "u", "p", null, null, null, null, null);

        ((Action)(() => SshTargetResolver.EnsureHostKeyPolicy(target, Options()))).Should().Throw<PermanentJobException>().WithMessage("*HostKeyFingerprint*");
        ((Action)(() => SshTargetResolver.EnsureHostKeyPolicy(target, Options(allowUnknown: true)))).Should().NotThrow();
        ((Action)(() => SshTargetResolver.EnsureHostKeyPolicy(target with { HostKeyFingerprint = "SHA256:x" }, Options()))).Should().NotThrow();
    }

    [Theory]
    [InlineData(0, 600, 0, 600)]
    [InlineData(30, 600, 0, 30)]
    [InlineData(5000, 600, 1200, 1200)]
    [InlineData(0, 600, 300, 300)]
    public void CommandTimeout_ShouldFallBackAndBeCapped(int requested, int defaultSeconds, int max, int expected)
        => SshTargetResolver.GetCommandTimeoutSeconds(requested, new SshWorkerOptions { DefaultCommandTimeoutSeconds = defaultSeconds, MaxCommandTimeoutSeconds = max }).Should().Be(expected);

    #endregion

    #region Options

    [Fact]
    public void Options_Defaults_ShouldBeValidAndSafe()
    {
        var options = new SshWorkerOptions();

        options.Validate().Should().BeEmpty();
        options.AllowUnknownHostKeys.Should().BeFalse();
        Options().Validate().Should().BeEmpty();
    }

    [Fact]
    public void Options_ShouldReportBrokenConnectionsAndLimits()
    {
        var options = new SshWorkerOptions
        {
            ConnectTimeoutSeconds = 0,
            DefaultCommandTimeoutSeconds = 900,
            MaxCommandTimeoutSeconds = 600,
            MaxCommands = 0,
            Connections = new()
            {
                ["NoHost"] = new() { Username = "u", Password = "p", HostKeyFingerprint = "x" },
                ["NoCredential"] = new() { Host = "h", Username = "u", HostKeyFingerprint = "x" },
                ["NoFingerprint"] = new() { Host = "h", Username = "u", Password = "p" },
                ["BadPort"] = new() { Host = "h", Port = 0, Username = "u", Password = "p", HostKeyFingerprint = "x" },
            },
        };

        var errors = options.Validate();

        errors.Should().Contain(e => e.Contains("ConnectTimeoutSeconds"));
        errors.Should().Contain(e => e.Contains("DefaultCommandTimeoutSeconds cannot be greater"));
        errors.Should().Contain(e => e.Contains("MaxCommands"));
        errors.Should().Contain(e => e.Contains("NoHost:Host"));
        errors.Should().Contain(e => e.Contains("NoCredential needs"));
        errors.Should().Contain(e => e.Contains("NoFingerprint:HostKeyFingerprint"));
        errors.Should().Contain(e => e.Contains("BadPort:Port"));

        options.AllowUnknownHostKeys = true;
        options.Validate().Should().NotContain(e => e.Contains("NoFingerprint"));
    }

    [Fact]
    public void JobData_Defaults_ShouldStopOnFailureAndFailOnNonZeroExit()
    {
        var data = new SshCommandJobData();

        data.Port.Should().Be(22);
        data.StopOnFirstFailure.Should().BeTrue();
        data.FailOnNonZeroExitCode.Should().BeTrue();
        data.CommandTimeoutSeconds.Should().Be(0);
    }

    #endregion
}
