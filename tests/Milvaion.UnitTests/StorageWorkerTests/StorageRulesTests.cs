using FluentAssertions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using StorageWorker.Jobs;
using StorageWorker.Options;
using StorageWorker.Services;
using System.Net;
using System.Text;

namespace Milvaion.UnitTests.StorageWorkerTests;

[Trait("Worker Unit Tests", "StorageWorker glob matching.")]
public class StorageGlobTests
{
    [Theory]
    [InlineData("*.csv", "a.csv", true)]
    [InlineData("*.csv", "dir/a.csv", false)]
    [InlineData("**/*.csv", "a.csv", true)]
    [InlineData("**/*.csv", "x/y/a.csv", true)]
    [InlineData("**/*.csv", "x/y/a.json", false)]
    [InlineData("**", "x/y/z", true)]
    [InlineData("report-??.txt", "report-01.txt", true)]
    [InlineData("report-??.txt", "report-1.txt", false)]
    [InlineData("*.{csv,json}", "a.json", true)]
    [InlineData("*.{csv,json}", "a.xml", false)]
    [InlineData("[ab]*.log", "b1.log", true)]
    [InlineData("[!ab]*.log", "b1.log", false)]
    [InlineData("[!ab]*.log", "c1.log", true)]
    [InlineData("a.b", "aXb", false)]
    [InlineData("2026/*/data.parquet", "2026/12/data.parquet", true)]
    [InlineData("2026/*/data.parquet", "2026/12/10/data.parquet", false)]
    [InlineData("(x)+$.txt", "(x)+$.txt", true)]
    public void Glob_ShouldMatchKeys(string glob, string key, bool expected)
        => StorageGlob.Compile(glob).IsMatch(key).Should().Be(expected);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void EmptyGlob_ShouldCompileToNull(string glob) => StorageGlob.Compile(glob).Should().BeNull();

    [Fact]
    public void UnclosedBrace_ShouldBePermanentError()
        => FluentActions.Invoking(() => StorageGlob.Compile("*.{csv")).Should().Throw<PermanentJobException>();

    [Theory]
    [InlineData("*.csv", false)]
    [InlineData("**/*.csv", true)]
    [InlineData("dir/*.csv", true)]
    public void SpansFolders_ShouldDetectDeepGlobs(string glob, bool expected) => StorageGlob.Compile(glob).SpansFolders.Should().Be(expected);
}

[Trait("Worker Unit Tests", "StorageWorker keys and paths.")]
public class StorageKeysTests
{
    [Theory]
    [InlineData("/a/b.txt", "a/b.txt")]
    [InlineData(@"a\b\c.txt", "a/b/c.txt")]
    [InlineData("  key.json ", "key.json")]
    public void NormalizeKey_ShouldCleanKeys(string key, string expected) => StorageKeys.NormalizeKey(key).Should().Be(expected);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("///")]
    [InlineData("a\u0001b")]
    public void NormalizeKey_ShouldRejectInvalidKeys(string key)
        => FluentActions.Invoking(() => StorageKeys.NormalizeKey(key)).Should().Throw<PermanentJobException>();

    [Fact]
    public void NormalizeKey_ShouldRejectTooLongKeys()
        => FluentActions.Invoking(() => StorageKeys.NormalizeKey(new string('a', StorageKeys.MaxKeyLength + 1))).Should().Throw<PermanentJobException>();

    [Theory]
    [InlineData(null, "")]
    [InlineData("/logs/", "logs/")]
    [InlineData("logs/2026", "logs/2026")]
    public void NormalizePrefix_ShouldKeepPrefixSemantics(string prefix, string expected) => StorageKeys.NormalizePrefix(prefix).Should().Be(expected);

    [Theory]
    [InlineData("logs/a.txt", "logs/", null, true, true)]
    [InlineData("logs/sub/a.txt", "logs/", null, false, false)]
    [InlineData("logs/sub/a.txt", "logs/", null, true, true)]
    [InlineData("other/a.txt", "logs/", null, true, false)]
    [InlineData("logs/a.csv", "logs/", "*.csv", true, true)]
    [InlineData("logs/a.txt", "logs/", "*.csv", true, false)]
    [InlineData("logs/sub/", "logs/", null, false, true)]
    public void Matches_ShouldApplyPrefixDepthAndGlob(string key, string prefix, string glob, bool recursive, bool expected)
        => StorageKeys.Matches(key, prefix, StorageGlob.Compile(glob), recursive).Should().Be(expected);

    [Theory]
    [InlineData("in/a.csv", null, "in/a.csv")]
    [InlineData("in/a.csv", "", "in/a.csv")]
    [InlineData("in/a.csv", "out/", "out/a.csv")]
    [InlineData("in/a.csv", "out/b.csv", "out/b.csv")]
    [InlineData("in/a.csv", "/out/b.csv", "out/b.csv")]
    public void DestinationKeyForSingle_ShouldFollowRules(string source, string destination, string expected)
        => StorageKeys.DestinationKeyForSingle(source, destination).Should().Be(expected);

    [Theory]
    [InlineData("in/2026/a.csv", "in/", "archive/", "archive/2026/a.csv")]
    [InlineData("in/a.csv", "in/", null, "a.csv")]
    [InlineData("a.csv", "", "x/", "x/a.csv")]
    public void DestinationKeyForPrefix_ShouldKeepRelativePart(string key, string sourcePrefix, string destinationPrefix, string expected)
        => StorageKeys.DestinationKeyForPrefix(key, sourcePrefix, destinationPrefix).Should().Be(expected);

    [Theory]
    [InlineData("a/b/c.txt", "c.txt")]
    [InlineData("c.txt", "c.txt")]
    [InlineData("a/b/", "b")]
    public void FileName_ShouldReturnLastSegment(string key, string expected) => StorageKeys.FileName(key).Should().Be(expected);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("a/b")]
    [InlineData("my bucket")]
    public void NormalizeBucket_ShouldRejectInvalidNames(string bucket)
        => FluentActions.Invoking(() => StorageKeys.NormalizeBucket(bucket)).Should().Throw<PermanentJobException>();

    [Fact]
    public void ResolveLocalPath_ShouldStayInsideWorkingDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "milvaion-storage-tests");

        StorageKeys.ResolveLocalPath(root, "exports/a.csv").Should().Be(Path.GetFullPath(Path.Combine(root, "exports", "a.csv")));
        StorageKeys.ResolveLocalPath(root, "exports/../b.csv").Should().Be(Path.GetFullPath(Path.Combine(root, "b.csv")));
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("a/../../outside.txt")]
    [InlineData("/etc/passwd")]
    [InlineData(@"C:\Windows\win.ini")]
    [InlineData("")]
    [InlineData("..")]
    public void ResolveLocalPath_ShouldRefuseEscapes(string path)
    {
        var root = Path.Combine(Path.GetTempPath(), "milvaion-storage-tests");

        FluentActions.Invoking(() => StorageKeys.ResolveLocalPath(root, path)).Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void ResolveLocalPath_ShouldRefuseSiblingWithSamePrefix()
    {
        var root = Path.Combine(Path.GetTempPath(), "work");

        FluentActions.Invoking(() => StorageKeys.ResolveLocalPath(root, "../work2/a.txt")).Should().Throw<PermanentJobException>();
    }

    [Theory]
    [InlineData(StorageProviderType.S3, "s3://b/k")]
    [InlineData(StorageProviderType.GoogleCloudStorage, "gs://b/k")]
    [InlineData(StorageProviderType.AzureBlob, "azure://b/k")]
    public void ObjectUri_ShouldUseProviderScheme(StorageProviderType provider, string expected)
        => StorageKeys.ObjectUri(provider, "b", "k").Should().Be(expected);
}

[Trait("Worker Unit Tests", "StorageWorker limits.")]
public class StorageLimitsTests
{
    [Theory]
    [InlineData(100, 1000, 100)]
    [InlineData(5000, 1000, 1000)]
    [InlineData(0, 1000, 1000)]
    [InlineData(-1, 1000, 1000)]
    [InlineData(50, 0, 50)]
    public void Effective_ShouldCapRequests(int requested, int hardLimit, int expected)
        => StorageLimits.Effective(requested, hardLimit).Should().Be(expected);

    [Fact]
    public void PresignExpiry_ShouldEnforceRange()
    {
        StorageLimits.PresignExpiry(3600, 604800).Should().Be(TimeSpan.FromHours(1));
        FluentActions.Invoking(() => StorageLimits.PresignExpiry(0, 604800)).Should().Throw<PermanentJobException>();
        FluentActions.Invoking(() => StorageLimits.PresignExpiry(604801, 604800)).Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void PrefixDelete_ShouldNeedConfirmation()
    {
        FluentActions.Invoking(() => StorageLimits.EnsurePrefixDeleteAllowed(new StorageDeleteJobData { Prefix = "tmp/" }, "tmp/"))
                     .Should().Throw<PermanentJobException>().WithMessage("*ConfirmDelete*");

        FluentActions.Invoking(() => StorageLimits.EnsurePrefixDeleteAllowed(new StorageDeleteJobData { Prefix = "tmp/", ConfirmDelete = true }, "tmp/"))
                     .Should().NotThrow();

        FluentActions.Invoking(() => StorageLimits.EnsurePrefixDeleteAllowed(new StorageDeleteJobData { Prefix = "tmp/", DryRun = true }, "tmp/"))
                     .Should().NotThrow();
    }

    [Fact]
    public void BucketWideDelete_ShouldNeedAllowEntireBucket()
    {
        FluentActions.Invoking(() => StorageLimits.EnsurePrefixDeleteAllowed(new StorageDeleteJobData { ConfirmDelete = true }, ""))
                     .Should().Throw<PermanentJobException>().WithMessage("*AllowEntireBucket*");

        FluentActions.Invoking(() => StorageLimits.EnsurePrefixDeleteAllowed(new StorageDeleteJobData { ConfirmDelete = true, AllowEntireBucket = true }, ""))
                     .Should().NotThrow();
    }

    [Fact]
    public void EnsureWithinLimit_ShouldFailOverLimit()
    {
        FluentActions.Invoking(() => StorageLimits.EnsureWithinLimit(100, 100, "Delete")).Should().NotThrow();
        FluentActions.Invoking(() => StorageLimits.EnsureWithinLimit(101, 100, "Delete")).Should().Throw<PermanentJobException>().WithMessage("*nothing was changed*");
    }

    [Fact]
    public void DecodeInlineContent_ShouldDecodeAndCap()
    {
        StorageLimits.DecodeInlineContent("héllo", InlineContentEncoding.Text, 100).Should().Equal(Encoding.UTF8.GetBytes("héllo"));
        StorageLimits.DecodeInlineContent(Convert.ToBase64String([1, 2, 3]), InlineContentEncoding.Base64, 100).Should().Equal(1, 2, 3);
        StorageLimits.DecodeInlineContent(null, InlineContentEncoding.Text, 100).Should().BeEmpty();

        FluentActions.Invoking(() => StorageLimits.DecodeInlineContent("not base64!", InlineContentEncoding.Base64, 100)).Should().Throw<PermanentJobException>();
        FluentActions.Invoking(() => StorageLimits.DecodeInlineContent(new string('x', 11), InlineContentEncoding.Text, 10)).Should().Throw<PermanentJobException>();
    }

    [Theory]
    [InlineData(403, true)]
    [InlineData(404, true)]
    [InlineData(412, true)]
    [InlineData(429, false)]
    [InlineData(500, false)]
    [InlineData(503, false)]
    [InlineData(0, false)]
    public void IsPermanentStatus_ShouldSeparateRetryable(int status, bool expected) => StorageLimits.IsPermanentStatus(status).Should().Be(expected);

    [Theory]
    [InlineData("a/b.csv", "text/csv")]
    [InlineData("a/b.JSON", "application/json")]
    [InlineData("a/b.parquet", "application/vnd.apache.parquet")]
    [InlineData("a/b", "application/octet-stream")]
    [InlineData("a/b.unknownext", "application/octet-stream")]
    public void ContentTypes_ShouldGuessFromExtension(string key, string expected) => ContentTypes.Guess(key).Should().Be(expected);
}

[Trait("Worker Unit Tests", "StorageWorker connection resolution.")]
public class StorageConnectionResolverTests
{
    private static StorageWorkerOptions Options(StorageConnectionConfig config) => new() { Connections = new() { ["Main"] = config } };

    private static StorageConnectionConfig S3() => new()
    {
        Provider = StorageProviderType.S3,
        Endpoint = "http://minio:9000",
        AccessKey = "config-key",
        SecretKey = "config-secret",
        DefaultBucket = "default-bucket"
    };

    [Fact]
    public void Resolve_ShouldUseDefaultBucket()
    {
        var resolved = StorageConnectionResolver.Resolve(Options(S3()), "Main", null, null);

        resolved.Bucket.Should().Be("default-bucket");
        resolved.UsesJobCredentials.Should().BeFalse();
        resolved.Config.AccessKey.Should().Be("config-key");
    }

    [Fact]
    public void Resolve_ShouldRejectUnknownConnection()
        => FluentActions.Invoking(() => StorageConnectionResolver.Resolve(Options(S3()), "Other", "b", null))
                        .Should().Throw<PermanentJobException>().WithMessage("*Available: Main*");

    [Fact]
    public void Resolve_ShouldRequireABucket()
    {
        var config = S3();
        config.DefaultBucket = null;

        FluentActions.Invoking(() => StorageConnectionResolver.Resolve(Options(config), "Main", null, null)).Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void Resolve_ShouldEnforceAllowedBuckets()
    {
        var config = S3();
        config.AllowedBuckets = ["reports"];

        FluentActions.Invoking(() => StorageConnectionResolver.Resolve(Options(config), "Main", "secrets", null)).Should().Throw<PermanentJobException>();
        StorageConnectionResolver.Resolve(Options(config), "Main", "reports", null).Bucket.Should().Be("reports");
    }

    [Fact]
    public void JobCredentials_ShouldReplaceTheWholeSetWithoutTouchingOptions()
    {
        var options = Options(S3());

        var resolved = StorageConnectionResolver.Resolve(options, "Main", null, new StorageCredentials { AccessKey = "job-key", SecretKey = "job-secret" });

        resolved.UsesJobCredentials.Should().BeTrue();
        resolved.Config.AccessKey.Should().Be("job-key");
        resolved.Config.SecretKey.Should().Be("job-secret");
        resolved.Config.Endpoint.Should().Be("http://minio:9000");
        options.Connections["Main"].AccessKey.Should().Be("config-key");
    }

    [Fact]
    public void JobCredentials_ShouldNotMixWithConfiguredSecret()
        => FluentActions.Invoking(() => StorageConnectionResolver.Resolve(Options(S3()), "Main", null, new StorageCredentials { AccessKey = "job-key" }))
                        .Should().Throw<PermanentJobException>().WithMessage("*both AccessKey and SecretKey*");

    [Fact]
    public void JobCredentials_ShouldBeRefusedWhenNotAllowed()
    {
        var config = S3();
        config.AllowJobCredentials = false;

        FluentActions.Invoking(() => StorageConnectionResolver.Resolve(Options(config), "Main", null, new StorageCredentials { AccessKey = "k", SecretKey = "s" }))
                     .Should().Throw<PermanentJobException>().WithMessage("*AllowJobCredentials*");
    }

    [Fact]
    public void ReadOnlyConnection_ShouldRefuseWrites()
    {
        var config = S3();
        config.ReadOnly = true;

        var resolved = StorageConnectionResolver.Resolve(Options(config), "Main", null, null);

        FluentActions.Invoking(() => resolved.EnsureWritable("Upload")).Should().Throw<PermanentJobException>().WithMessage("*read-only*");
    }

    [Fact]
    public void Azure_ShouldNeedConnectionStringOrAccountUrlWithCredential()
    {
        var config = new StorageConnectionConfig { Provider = StorageProviderType.AzureBlob, DefaultBucket = "c" };

        FluentActions.Invoking(() => StorageConnectionResolver.Resolve(Options(config), "Main", null, null)).Should().Throw<PermanentJobException>();

        config.AccountUrl = "https://acct.blob.core.windows.net";
        FluentActions.Invoking(() => StorageConnectionResolver.Resolve(Options(config), "Main", null, null)).Should().Throw<PermanentJobException>();

        config.AccountName = "acct";
        config.AccountKey = "a2V5";
        StorageConnectionResolver.Resolve(Options(config), "Main", null, null).Config.AccountName.Should().Be("acct");
    }

    [Fact]
    public void S3_ShouldRejectNonHttpEndpoint()
    {
        var config = S3();
        config.Endpoint = "file:///etc";

        FluentActions.Invoking(() => StorageConnectionResolver.Resolve(Options(config), "Main", null, null)).Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void HasAny_ShouldIgnoreBlankFields()
    {
        StorageConnectionResolver.HasAny(null).Should().BeFalse();
        StorageConnectionResolver.HasAny(new StorageCredentials { AccessKey = " " }).Should().BeFalse();
        StorageConnectionResolver.HasAny(new StorageCredentials { SasToken = "sv=1" }).Should().BeTrue();
    }
}

[Trait("Worker Unit Tests", "StorageWorker URL source policy.")]
public class UrlSourcePolicyTests
{
    [Theory]
    [InlineData("http://127.0.0.1/x")]
    [InlineData("http://169.254.169.254/latest/meta-data")]
    [InlineData("http://10.0.0.5/file")]
    [InlineData("http://[::1]/file")]
    [InlineData("ftp://example.com/file")]
    [InlineData("not a url")]
    public void ShouldRefuseInternalOrInvalidUrls(string url)
        => FluentActions.Invoking(() => new UrlSourcePolicy(new StorageUrlSourceOptions()).EnsureUrlAllowed(url)).Should().Throw<PermanentJobException>();

    [Fact]
    public void ShouldAllowPublicUrls()
        => new UrlSourcePolicy(new StorageUrlSourceOptions()).EnsureUrlAllowed("https://example.com/data.csv").Host.Should().Be("example.com");

    [Fact]
    public void ShouldRefuseWhenDisabled()
        => FluentActions.Invoking(() => new UrlSourcePolicy(new StorageUrlSourceOptions { Enabled = false }).EnsureUrlAllowed("https://example.com/a"))
                        .Should().Throw<PermanentJobException>();

    [Fact]
    public void ShouldEnforceAllowedHosts()
    {
        var policy = new UrlSourcePolicy(new StorageUrlSourceOptions { AllowedHosts = ["*.example.com", "data.org"] });

        policy.IsHostAllowed("files.example.com").Should().BeTrue();
        policy.IsHostAllowed("example.com").Should().BeFalse();
        policy.IsHostAllowed("evil-example.com").Should().BeFalse();
        policy.IsHostAllowed("DATA.org").Should().BeTrue();
        policy.IsHostAllowed("other.org").Should().BeFalse();
    }

    [Fact]
    public void ShouldAllowPrivateAddressesWhenConfigured()
    {
        var policy = new UrlSourcePolicy(new StorageUrlSourceOptions { BlockPrivateNetworks = false });

        policy.IsAddressAllowed(IPAddress.Parse("10.0.0.1")).Should().BeTrue();
        policy.EnsureUrlAllowed("http://minio:9000/x").Host.Should().Be("minio");
    }

    [Theory]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("64:ff9b::a9fe:a9fe")]
    [InlineData("fd00::1")]
    public void ShouldBlockMappedAndPrivateIpv6(string address)
        => new UrlSourcePolicy(new StorageUrlSourceOptions()).IsAddressAllowed(IPAddress.Parse(address)).Should().BeFalse();
}
