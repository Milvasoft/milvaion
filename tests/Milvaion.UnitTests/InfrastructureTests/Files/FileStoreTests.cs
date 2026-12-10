using FluentAssertions;
using Milvaion.Application.Interfaces.Files;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Domain;
using Milvaion.Infrastructure.Services.Files;
using System.Security.Cryptography;
using System.Text;

namespace Milvaion.UnitTests.InfrastructureTests.Files;

[Trait("Infrastructure Unit Tests", "File store unit tests.")]
public class FileKeysTests
{
    [Fact]
    public void Build_ShouldPutProjectScopeIdAndSafeName()
    {
        var id = Guid.Parse("0193b6a1-7c2e-7d4f-9a1b-2c3d4e5f6a7b");

        FileKeys.Build("/tenant-a/", 7, "runs", id, "C:\\temp\\My Report (1).csv")
            .Should().Be("tenant-a/7/runs/0193b6a17c2e7d4f9a1b2c3d4e5f6a7b/My_Report__1_.csv");

        FileKeys.Build(null, 1, "uploads", id, "a.txt").Should().StartWith("1/uploads/");
    }

    [Theory]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("..hidden", "hidden")]
    [InlineData("ğüş.txt", "___.txt")]
    [InlineData("???", "file")]
    [InlineData("", "file")]
    public void SafeName_ShouldKeepOnlySafeCharacters(string name, string expected) => FileKeys.SafeName(name).Should().Be(expected);

    [Fact]
    public void SafeName_ShouldCutLongNames_KeepingTheExtension()
    {
        var safe = FileKeys.SafeName(new string('a', 400) + ".csv");

        safe.Should().HaveLength(FileKeys.MaxKeyNameLength).And.EndWith(".csv");
    }

    [Theory]
    [InlineData("report.csv", true)]
    [InlineData("dir/report.csv", true)]
    [InlineData("", false)]
    [InlineData("..", false)]
    [InlineData("a\u0001b", false)]
    public void ValidateName_ShouldRefuseUnusableNames(string name, bool valid) => (FileKeys.ValidateName(name) is null).Should().Be(valid);

    [Theory]
    [InlineData("text/csv", "text/csv")]
    [InlineData("Text/CSV; charset=utf-8", "text/csv")]
    [InlineData("not a type", FileKeys.DefaultContentType)]
    [InlineData(null, FileKeys.DefaultContentType)]
    public void NormalizeContentType_ShouldAcceptOnlyPlainTypes(string input, string expected) => FileKeys.NormalizeContentType(input).Should().Be(expected);
}

[Trait("Infrastructure Unit Tests", "File store unit tests.")]
public class FileRetentionTests
{
    private static readonly DateTime _now = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

    private static FileStoreOptions Options(int defaultDays = 30, int maxDays = 365) => new() { DefaultRetentionDays = defaultDays, MaxRetentionDays = maxDays, PendingUploadHours = 24 };

    [Fact]
    public void ExpiresAt_ShouldUseTheDefault_WhenNothingIsAsked() => FileRetention.ExpiresAt(_now, null, Options()).Should().Be(_now.AddDays(30));

    [Fact]
    public void ExpiresAt_ShouldCapTheRequest_ByTheMaximum() => FileRetention.ExpiresAt(_now, 1000, Options()).Should().Be(_now.AddDays(365));

    [Fact]
    public void ExpiresAt_ShouldGiveTheMaximum_ForZero() => FileRetention.ExpiresAt(_now, 0, Options()).Should().Be(_now.AddDays(365));

    [Fact]
    public void ExpiresAt_ShouldKeepForever_WhenThereIsNoLimit() => FileRetention.ExpiresAt(_now, 0, Options(maxDays: 0)).Should().BeNull();

    [Fact]
    public void Expired_ShouldSelectExpiredAndAbandonedFiles_Only()
    {
        var files = new[]
        {
            new StoredFile { Name = "expired", Status = StoredFileStatus.Available, ExpiresAt = _now.AddMinutes(-1), CreationDate = _now.AddDays(-40) },
            new StoredFile { Name = "live", Status = StoredFileStatus.Available, ExpiresAt = _now.AddDays(1), CreationDate = _now.AddDays(-1) },
            new StoredFile { Name = "kept", Status = StoredFileStatus.Available, ExpiresAt = null, CreationDate = _now.AddDays(-400) },
            new StoredFile { Name = "abandoned", Status = StoredFileStatus.Pending, ExpiresAt = _now.AddDays(10), CreationDate = _now.AddHours(-25) },
            new StoredFile { Name = "uploading", Status = StoredFileStatus.Pending, ExpiresAt = _now.AddDays(10), CreationDate = _now.AddHours(-1) },
        };

        var selected = files.AsQueryable().Where(FileRetention.Expired(_now, Options())).Select(f => f.Name);

        selected.Should().BeEquivalentTo("expired", "abandoned");
    }
}

[Trait("Infrastructure Unit Tests", "File store unit tests.")]
public class FileUrlSignerTests
{
    private static readonly DateTime _now = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
    private readonly FileUrlSigner _signer = new(new string('k', 40));

    [Fact]
    public void Token_ShouldRoundTrip_ForTheSameMethod()
    {
        var token = _signer.CreateToken("GET", "1/runs/x/a.csv", _now.AddMinutes(15), downloadName: "a.csv");

        var claims = _signer.Validate(token, "GET", _now);

        claims.Should().NotBeNull();
        claims.Key.Should().Be("1/runs/x/a.csv");
        claims.Name.Should().Be("a.csv");
    }

    [Fact]
    public void Token_ShouldBeRefused_ForAnotherMethod_AfterExpiry_OrWhenChanged()
    {
        var token = _signer.CreateToken("GET", "1/runs/x/a.csv", _now.AddMinutes(15));

        _signer.Validate(token, "PUT", _now).Should().BeNull();
        _signer.Validate(token, "GET", _now.AddMinutes(16)).Should().BeNull();
        _signer.Validate(token[..^2] + (token[^2] == 'A' ? "B" : "A") + token[^1], "GET", _now).Should().BeNull();
        new FileUrlSigner(new string('z', 40)).Validate(token, "GET", _now).Should().BeNull();
        _signer.Validate("garbage", "GET", _now).Should().BeNull();
    }

    [Fact]
    public void Url_ShouldBeRelativeToTheApi() => _signer.CreateUrl("GET", "k", _now.AddMinutes(1)).Should().StartWith(FileUrlSigner.BlobPath + "?token=");

    [Fact]
    public void Constructor_ShouldRefuseShortKeys_AndMakeAnEphemeralOne_WhenEmpty()
    {
        FluentActions.Invoking(() => new FileUrlSigner("short")).Should().Throw<Exception>();
        new FileUrlSigner(null).IsEphemeral.Should().BeTrue();
        _signer.IsEphemeral.Should().BeFalse();
    }

    [Fact]
    public void Attachment_ShouldCarryAnAsciiAndAUtf8Name()
    {
        var header = FileContentDisposition.Attachment("rapor ğ.csv");

        header.Should().StartWith("attachment;").And.Contain("filename*=UTF-8''");
    }
}

[Trait("Infrastructure Unit Tests", "File store unit tests.")]
public sealed class LocalFileStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "milvaion-files-" + Guid.NewGuid().ToString("N"));
    private readonly LocalFileStore _store;

    public LocalFileStoreTests() => _store = new LocalFileStore(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }

    [Fact]
    public async Task PutGetHeadListCopyDelete_ShouldRoundTrip()
    {
        var bytes = Encoding.UTF8.GetBytes("id,name\n1,a\n");

        await _store.PutAsync("1/runs/abc/a.csv", new MemoryStream(bytes), "text/csv");

        (await _store.HeadAsync("1/runs/abc/a.csv")).Size.Should().Be(bytes.Length);

        await using (var read = await _store.GetAsync("1/runs/abc/a.csv"))
        using (var copy = new MemoryStream())
        {
            await read.CopyToAsync(copy);
            copy.ToArray().Should().Equal(bytes);
        }

        await _store.CopyAsync("1/runs/abc/a.csv", "1/uploads/def/b.csv");

        var listed = new List<string>();
        await foreach (var item in _store.ListAsync("1/"))
            listed.Add(item.Key);

        listed.Should().BeEquivalentTo("1/runs/abc/a.csv", "1/uploads/def/b.csv");

        await _store.DeleteAsync("1/runs/abc/a.csv");

        (await _store.GetAsync("1/runs/abc/a.csv")).Should().BeNull();
        (await _store.HeadAsync("1/runs/abc/a.csv")).Should().BeNull();
        Directory.Exists(Path.Combine(_root, "1", "runs")).Should().BeFalse("empty folders are removed");

        await _store.CheckHealthAsync();
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("1/../../outside.txt")]
    [InlineData("C:/windows/x")]
    [InlineData("1/./a")]
    public void PathOf_ShouldRefuseKeysThatLeaveTheRoot(string key) => FluentActions.Invoking(() => _store.PathOf(key)).Should().Throw<Exception>();

    [Fact]
    public async Task Presigning_ShouldNotBeSupported()
    {
        _store.SupportsPresignedUrls.Should().BeFalse();
        (await _store.PresignGetAsync("k", TimeSpan.FromMinutes(1), "a")).Should().BeNull();
    }

    [Fact]
    public async Task HashingReadStream_ShouldCountHashAndLimit()
    {
        var bytes = Encoding.UTF8.GetBytes("hello");

        await using (var stream = new HashingReadStream(new MemoryStream(bytes), 10))
        {
            await stream.CopyToAsync(Stream.Null);
            stream.BytesRead.Should().Be(5);
            stream.Checksum.Should().Be(Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }

        await using var limited = new HashingReadStream(new MemoryStream(new byte[20]), 10);

        await FluentActions.Awaiting(() => limited.CopyToAsync(Stream.Null)).Should().ThrowAsync<FileTooLargeException>();
    }
}
