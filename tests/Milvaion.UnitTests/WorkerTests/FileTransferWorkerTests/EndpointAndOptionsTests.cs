using FileTransferWorker.Jobs;
using FileTransferWorker.Options;
using FileTransferWorker.Services;
using FluentAssertions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Security.Cryptography;

namespace Milvaion.UnitTests.WorkerTests.FileTransferWorkerTests;

[Trait("Worker Unit Tests", "FileTransferWorker endpoint resolution and option validation.")]
public class EndpointAndOptionsTests
{
    private static FileTransferWorkerOptions Options(bool allowInline = true, bool allowUnknown = false, params string[] allowedHosts) => new()
    {
        AllowInlineConnections = allowInline,
        AllowUnknownHostKeys = allowUnknown,
        AllowedHosts = [.. allowedHosts],
        Connections = new()
        {
            ["Partner"] = new() { Protocol = FileProtocol.Sftp, Host = "sftp.partner.com", Username = "acme", Password = "secret", HostKeyFingerprint = "SHA256:abc", BasePath = "/outbound" },
            ["Archive"] = new() { Protocol = FileProtocol.Smb, Host = "fs01", Share = "archive", Username = "svc", Password = "p" },
            ["Home"] = new() { Protocol = FileProtocol.Ftps, Host = "ftp.example.com", Username = "u", Password = "p", BasePath = "data" },
        },
    };

    #region Resolve

    [Fact]
    public void Resolve_NoSettingsOrLocal_ShouldBeTheWorkspace()
    {
        EndpointResolver.Resolve(null, Options()).Protocol.Should().Be(FileProtocol.Local);
        EndpointResolver.Resolve(new EndpointSettings { Protocol = FileProtocol.Local }, Options()).Protocol.Should().Be(FileProtocol.Local);
        EndpointResolver.Workspace.Describe().Should().Be("workspace");
    }

    [Fact]
    public void Resolve_NamedConnection_ShouldUseItAndOnlyNarrowTheBasePath()
    {
        var target = EndpointResolver.Resolve(new EndpointSettings { Connection = "partner", BasePath = "daily" }, Options());

        target.Host.Should().Be("sftp.partner.com");
        target.Port.Should().Be(22);
        target.BasePath.Should().Be("/outbound/daily");
        target.ConnectionName.Should().Be("Partner");

        var escape = () => EndpointResolver.Resolve(new EndpointSettings { Connection = "Partner", BasePath = "../etc" }, Options());

        escape.Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void Resolve_NamedConnectionWithItsOwnHostOrCredentials_ShouldBeRefused()
    {
        foreach (var settings in new[]
        {
            new EndpointSettings { Connection = "Partner", Host = "evil.com" },
            new EndpointSettings { Connection = "Partner", Password = "x" },
            new EndpointSettings { Connection = "Partner", Port = 2222 },
            new EndpointSettings { Connection = "Partner", HostKeyFingerprint = "SHA256:x" },
            new EndpointSettings { Connection = "Archive", Share = "c$" },
        })
        {
            var act = () => EndpointResolver.Resolve(settings, Options());

            act.Should().Throw<PermanentJobException>().WithMessage("*one or the other*");
        }
    }

    [Fact]
    public void Resolve_UnknownConnection_ShouldListTheAvailableOnes()
        => ((Action)(() => EndpointResolver.Resolve(new EndpointSettings { Connection = "Nope" }, Options()))).Should().Throw<PermanentJobException>().WithMessage("*Partner*Archive*");

    [Theory]
    [InlineData(FileProtocol.Sftp, 0, 22)]
    [InlineData(FileProtocol.Ftp, 0, 21)]
    [InlineData(FileProtocol.Ftps, 0, 21)]
    [InlineData(FileProtocol.FtpsImplicit, 0, 990)]
    [InlineData(FileProtocol.Smb, 0, 445)]
    [InlineData(FileProtocol.Sftp, 2222, 2222)]
    public void DefaultPort_ShouldFollowTheProtocol(FileProtocol protocol, int port, int expected) => EndpointResolver.DefaultPort(protocol, port).Should().Be(expected);

    [Fact]
    public void Resolve_Inline_ShouldCheckRequiredFieldsPerProtocol()
    {
        var options = Options();

        ((Action)(() => EndpointResolver.Resolve(new EndpointSettings { Protocol = FileProtocol.Sftp, Host = "h", Password = "p" }, options))).Should().Throw<PermanentJobException>().WithMessage("Username*");
        ((Action)(() => EndpointResolver.Resolve(new EndpointSettings { Protocol = FileProtocol.Sftp, Host = "h", Username = "u" }, options))).Should().Throw<PermanentJobException>().WithMessage("*password or a private key*");
        ((Action)(() => EndpointResolver.Resolve(new EndpointSettings { Protocol = FileProtocol.Smb, Host = "h" }, options))).Should().Throw<PermanentJobException>().WithMessage("Share*");
        ((Action)(() => EndpointResolver.Resolve(new EndpointSettings { Protocol = FileProtocol.Smb, Host = "h", Share = "s", Port = 139 }, options))).Should().Throw<PermanentJobException>().WithMessage("*445*");
        ((Action)(() => EndpointResolver.Resolve(new EndpointSettings { Protocol = FileProtocol.Ftp }, options))).Should().Throw<PermanentJobException>().WithMessage("Host*");

        // Anonymous FTP needs no user
        var ftp = EndpointResolver.Resolve(new EndpointSettings { Protocol = FileProtocol.Ftp, Host = "ftp.example.com", BasePath = "pub/" }, options);

        ftp.Port.Should().Be(21);
        ftp.BasePath.Should().Be("pub");
    }

    [Fact]
    public void Resolve_Inline_ShouldHonourAllowInlineAndAllowedHosts()
    {
        var settings = new EndpointSettings { Protocol = FileProtocol.Ftp, Host = "ftp.other.com" };

        ((Action)(() => EndpointResolver.Resolve(settings, Options(allowInline: false)))).Should().Throw<PermanentJobException>().WithMessage("*AllowInlineConnections*");
        ((Action)(() => EndpointResolver.Resolve(settings, Options(true, false, "*.example.com")))).Should().Throw<PermanentJobException>().WithMessage("*AllowedHosts*");
        EndpointResolver.Resolve(FtpSettings("ftp.example.com"), Options(true, false, "*.example.com")).Host.Should().Be("ftp.example.com");

        // The workspace is always allowed
        EndpointResolver.Resolve(null, Options(allowInline: false)).Protocol.Should().Be(FileProtocol.Local);
    }

    private static EndpointSettings FtpSettings(string host) => new() { Protocol = FileProtocol.Ftp, Host = host };

    [Fact]
    public void HostKeyPolicy_ShouldApplyOnlyToSftpWithoutFingerprint()
    {
        var sftp = new EndpointTarget { Protocol = FileProtocol.Sftp, Host = "h" };

        ((Action)(() => EndpointResolver.EnsureHostKeyPolicy(sftp, Options()))).Should().Throw<PermanentJobException>().WithMessage("*HostKeyFingerprint*");
        ((Action)(() => EndpointResolver.EnsureHostKeyPolicy(sftp, Options(allowUnknown: true)))).Should().NotThrow();
        ((Action)(() => EndpointResolver.EnsureHostKeyPolicy(sftp with { HostKeyFingerprint = "SHA256:x" }, Options()))).Should().NotThrow();
        ((Action)(() => EndpointResolver.EnsureHostKeyPolicy(new EndpointTarget { Protocol = FileProtocol.Ftps, Host = "h" }, Options()))).Should().NotThrow();
    }

    #endregion

    #region Base paths

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("/", "/")]
    [InlineData("/data/in/", "/data/in")]
    [InlineData("data/in", "data/in")]
    [InlineData("./data", "data")]
    public void NormalizeBasePath_ShouldKeepAbsoluteAndRelativeApart(string input, string expected) => EndpointResolver.NormalizeBasePath(input).Should().Be(expected);

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("/out", null, "/out")]
    [InlineData("/out", "daily", "/out/daily")]
    [InlineData("/out", "/daily/", "/out/daily")]
    [InlineData("data", "x", "data/x")]
    [InlineData(null, "x/y", "x/y")]
    [InlineData("data", "/", "data")]
    public void CombineBasePaths_ShouldNestTheJobBelowTheConnection(string connection, string job, string expected)
        => EndpointResolver.CombineBasePaths(connection, job).Should().Be(expected);

    [Theory]
    [InlineData(null, "/home/acme", "/home/acme")]
    [InlineData("in", "/home/acme", "/home/acme/in")]
    [InlineData("/srv/in", "/home/acme", "/srv/in")]
    [InlineData(null, null, "/")]
    public void EffectiveBasePath_ShouldResolveRelativeToTheLoginFolder(string basePath, string home, string expected)
        => EndpointResolver.GetEffectiveBasePath(basePath, home).Should().Be(expected);

    [Fact]
    public void Describe_ShouldShowWhereButNeverCredentials()
    {
        var target = EndpointResolver.Resolve(new EndpointSettings { Connection = "Partner" }, Options());

        target.Describe().Should().Be("sftp://acme@sftp.partner.com:22/outbound");
        target.Describe().Should().NotContain("secret");

        EndpointResolver.Resolve(new EndpointSettings { Connection = "Archive" }, Options()).Describe().Should().Be("smb://svc@fs01:445/archive");
        EndpointResolver.Resolve(new EndpointSettings { Connection = "Home" }, Options()).Describe().Should().Be("ftpes://u@ftp.example.com:21/data");
    }

    [Fact]
    public void CertificateMatches_ShouldCompareSha256InAnyHexForm()
    {
        var raw = new byte[] { 0x30, 0x82, 0x01, 0x0a };
        var hex = Convert.ToHexString(SHA256.HashData(raw));

        EndpointResolver.CertificateMatches(hex, raw).Should().BeTrue();
        EndpointResolver.CertificateMatches(hex.ToLowerInvariant(), raw).Should().BeTrue();
        EndpointResolver.CertificateMatches(string.Join(":", hex.Chunk(2).Select(c => new string(c))), raw).Should().BeTrue();
        EndpointResolver.CertificateMatches("SHA256=" + hex, raw).Should().BeTrue();
        EndpointResolver.CertificateMatches(new string('0', 64), raw).Should().BeFalse();
        EndpointResolver.CertificateMatches(hex, null).Should().BeFalse();
        EndpointResolver.CertificateMatches("", raw).Should().BeFalse();
    }

    #endregion

    #region Options

    [Fact]
    public void Options_Defaults_ShouldBeValidAndSafe()
    {
        var options = new FileTransferWorkerOptions();

        options.Validate().Should().BeEmpty();
        options.AllowUnknownHostKeys.Should().BeFalse();
        options.AllowInvalidCertificates.Should().BeFalse();
        options.MaxExtractedBytes.Should().BeGreaterThan(0);
        Options().Validate().Should().BeEmpty();
    }

    [Fact]
    public void Options_ShouldReportBrokenSettings()
    {
        var options = new FileTransferWorkerOptions
        {
            WorkingDirectory = " ",
            MaxFilesPerJob = 0,
            MaxExtractedBytes = 0,
            WorkspaceRetentionHours = -1,
            Connections = new()
            {
                ["Local"] = new() { Protocol = FileProtocol.Local },
                ["NoHost"] = new() { Protocol = FileProtocol.Ftp },
                ["SmbNoShare"] = new() { Protocol = FileProtocol.Smb, Host = "h" },
                ["SmbPort"] = new() { Protocol = FileProtocol.Smb, Host = "h", Share = "s", Port = 139 },
                ["SftpBare"] = new() { Protocol = FileProtocol.Sftp, Host = "h" },
            },
            PgpKeys = new() { ["Empty"] = new() },
        };

        var errors = options.Validate();

        errors.Should().Contain(e => e.Contains("WorkingDirectory"));
        errors.Should().Contain(e => e.Contains("MaxFilesPerJob"));
        errors.Should().Contain(e => e.Contains("MaxExtractedBytes"));
        errors.Should().Contain(e => e.Contains("WorkspaceRetentionHours"));
        errors.Should().Contain(e => e.Contains("Local:Protocol"));
        errors.Should().Contain(e => e.Contains("NoHost:Host"));
        errors.Should().Contain(e => e.Contains("SmbNoShare:Share"));
        errors.Should().Contain(e => e.Contains("SmbPort:Port"));
        errors.Should().Contain(e => e.Contains("SftpBare:Username"));
        errors.Should().Contain(e => e.Contains("SftpBare needs"));
        errors.Should().Contain(e => e.Contains("SftpBare:HostKeyFingerprint"));
        errors.Should().Contain(e => e.Contains("PgpKeys:Empty"));
    }

    #endregion
}
