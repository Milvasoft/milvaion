using FileTransferWorker.Jobs;
using FileTransferWorker.Options;
using FileTransferWorker.Services;
using FileTransferWorker.Services.Endpoints;
using FluentAssertions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;

namespace Milvaion.UnitTests.WorkerTests.FileTransferWorkerTests;

[Trait("Worker Unit Tests", "FileTransferWorker workspaces, local endpoint and archives.")]
public sealed class WorkspaceAndArchiveTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "milvaion-ftw-tests", Guid.NewGuid().ToString("N"));

    public WorkspaceAndArchiveTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string Write(string relative, string content)
    {
        var full = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);

        return full;
    }

    private static readonly ExtractionLimits _limits = new(1024 * 1024, 1000);

    #region Workspace

    [Theory]
    [InlineData("0193a0b0-0000-7000-8000-000000000001", "0193a0b0-0000-7000-8000-000000000001")]
    [InlineData("nightly_export.v2", "nightly_export.v2")]
    public void FolderName_PlainIds_ShouldBeKept(string id, string expected) => WorkspaceManager.ToFolderName(id).Should().Be(expected);

    [Theory]
    [InlineData("../../etc")]
    [InlineData("a/b")]
    [InlineData("..")]
    [InlineData(".hidden")]
    [InlineData("C:\\Windows")]
    [InlineData("a..b")]
    public void FolderName_UnsafeIds_ShouldBeHashed(string id)
    {
        var name = WorkspaceManager.ToFolderName(id);

        name.Should().StartWith("h-").And.HaveLength(34).And.MatchRegex("^h-[0-9a-f]{32}$");
        WorkspaceManager.ToFolderName(id).Should().Be(name);
    }

    [Fact]
    public void WorkspaceId_ShouldFallBackToTheOccurrence()
    {
        var occurrence = Guid.NewGuid();

        WorkspaceManager.GetWorkspaceId(null, occurrence).Should().Be(occurrence.ToString("N"));
        WorkspaceManager.GetWorkspaceId("  run-1 ", occurrence).Should().Be("run-1");
    }

    [Fact]
    public void Open_ShouldSeparateProjectsAndCleanupShouldRemoveOnlyExpiredWorkspaces()
    {
        var options = new FileTransferWorkerOptions { WorkingDirectory = _root, WorkspaceRetentionHours = 24 };

        var a = WorkspaceManager.Open(options, 1, "run-1");
        var b = WorkspaceManager.Open(options, 2, "run-1");
        var old = WorkspaceManager.Open(options, 1, "old-run");

        a.Should().NotBe(b);
        a.Should().EndWith(Path.Combine("p1", "run-1"));
        b.Should().EndWith(Path.Combine("p2", "run-1"));

        Directory.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(-30));

        WorkspaceManager.CleanupExpired(options, DateTime.UtcNow, force: true).Should().Be(1);

        Directory.Exists(old).Should().BeFalse();
        Directory.Exists(a).Should().BeTrue();
        Directory.Exists(b).Should().BeTrue();

        WorkspaceManager.CleanupExpired(new FileTransferWorkerOptions { WorkingDirectory = _root, WorkspaceRetentionHours = 0 }, DateTime.UtcNow.AddYears(1), force: true).Should().Be(0);
    }

    [Fact]
    public async Task LocalEndpoint_ShouldStayInsideItsRootAndRoundTripFiles()
    {
        var endpoint = new LocalFileEndpoint(_root);
        await endpoint.ConnectAsync(CancellationToken.None);

        ((Action)(() => endpoint.ToFullPath("../outside.txt"))).Should().Throw<PermanentJobException>();
        endpoint.ToFullPath("/a/b.txt").Should().Be(Path.Combine(_root, "a", "b.txt"));
        endpoint.ToEndpointPath(Path.Combine(_root, "a", "b.txt")).Should().Be("/a/b.txt");

        await endpoint.CreateDirectoryAsync("/in", CancellationToken.None);

        using (var upload = new MemoryStream(Encoding.UTF8.GetBytes("hello")))
            await endpoint.UploadAsync(upload, "/in/hello.txt", CancellationToken.None);

        var entry = await endpoint.GetEntryAsync("/in/hello.txt", CancellationToken.None);

        entry.Should().NotBeNull();
        entry.Size.Should().Be(5);
        entry.IsDirectory.Should().BeFalse();

        using var download = new MemoryStream();
        await endpoint.DownloadAsync("/in/hello.txt", download, CancellationToken.None);
        Encoding.UTF8.GetString(download.ToArray()).Should().Be("hello");

        // Temporary files of running jobs are not listed
        Write("in/.hello.txt.0123abcd.part", "x");
        Write("in/report.1a2b3c4d.part", "x");
        Write("in/keep.part", "x");

        var listed = await endpoint.ListAsync("/in", CancellationToken.None);

        listed.Select(e => e.Name).Should().BeEquivalentTo(["hello.txt", "keep.part"]);

        await endpoint.MoveAsync("/in/hello.txt", "/in/renamed.txt", false, CancellationToken.None);
        (await endpoint.GetEntryAsync("/in/hello.txt", CancellationToken.None)).Should().BeNull();
        (await endpoint.GetEntryAsync("/in/renamed.txt", CancellationToken.None)).Should().NotBeNull();

        ((Func<Task>)(() => endpoint.DeleteDirectoryAsync("/", CancellationToken.None))).Should().ThrowAsync<PermanentJobException>().Wait();
    }

    #endregion

    #region Archives

    [Theory]
    [InlineData(ArchiveFormat.Zip, "out/bundle.zip")]
    [InlineData(ArchiveFormat.TarGz, "out/bundle.tar.gz")]
    [InlineData(ArchiveFormat.Tar, "out/bundle.tar")]
    public async Task Archive_ShouldRoundTripFilesAndFolders(ArchiveFormat format, string archiveName)
    {
        var a = Write("src/a.txt", "alpha");
        var b = Write("src/sub/b.csv", "beta,1\ngamma,2");
        var archive = Path.Combine(_root, archiveName);

        await ArchiveService.CreateAsync(format, archive, [new ArchiveInput(a, "a.txt"), new ArchiveInput(b, "sub/b.csv")], ArchiveCompressionLevel.Optimal, CancellationToken.None);

        File.Exists(archive).Should().BeTrue();
        Directory.GetFiles(Path.GetDirectoryName(archive)!).Should().ContainSingle("no temporary file is left behind");

        ArchiveService.DetectFormat(archive).Should().Be(format);

        var output = Path.Combine(_root, "unpacked");
        var written = await ArchiveService.ExtractAsync(archive, ArchiveFormat.Auto, output, OverwritePolicy.Overwrite, _limits, null, CancellationToken.None);

        written.Should().HaveCount(2);
        File.ReadAllText(Path.Combine(output, "a.txt")).Should().Be("alpha");
        File.ReadAllText(Path.Combine(output, "sub", "b.csv")).Should().Be("beta,1\ngamma,2");
    }

    [Fact]
    public async Task Gzip_ShouldRoundTripOneFile()
    {
        var source = Write("data/report.csv", string.Concat(Enumerable.Repeat("line,of,data\n", 200)));
        var gz = source + ".gz";

        await ArchiveService.GzipFileAsync(source, gz, ArchiveCompressionLevel.SmallestSize, CancellationToken.None);

        new FileInfo(gz).Length.Should().BeLessThan(new FileInfo(source).Length);

        var output = Path.Combine(_root, "gunzip");
        var written = await ArchiveService.ExtractAsync(gz, ArchiveFormat.Auto, output, OverwritePolicy.Overwrite, _limits, null, CancellationToken.None);

        written.Should().ContainSingle().Which.Should().Be(Path.Combine(output, "report.csv"));
        File.ReadAllText(written[0]).Should().Be(File.ReadAllText(source));
    }

    [Fact]
    public void DetectFormat_ShouldReadMagicBytesWhenTheNameSaysNothing()
    {
        var zip = Path.Combine(_root, "noext1");

        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            archive.CreateEntry("x.txt");

        ArchiveService.DetectFormat(zip).Should().Be(ArchiveFormat.Zip);

        var gz = Path.Combine(_root, "noext2");

        using (var file = File.Create(gz))
        using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
            gzip.Write("abc"u8);

        ArchiveService.DetectFormat(gz).Should().Be(ArchiveFormat.Gzip);

        var unknown = Write("noext3", "just text");

        ((Action)(() => ArchiveService.DetectFormat(unknown))).Should().Throw<PermanentJobException>();
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("a/../../evil.txt")]
    [InlineData("/etc/evil.txt")]
    [InlineData("C:/evil.txt")]
    public async Task Extract_ZipSlipEntries_ShouldBeRefused(string entryName)
    {
        var zip = Path.Combine(_root, "slip.zip");

        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry(entryName).Open()))
            writer.Write("pwned");

        var act = () => ArchiveService.ExtractAsync(zip, ArchiveFormat.Zip, Path.Combine(_root, "out"), OverwritePolicy.Overwrite, _limits, null, CancellationToken.None);

        await act.Should().ThrowAsync<PermanentJobException>();
        File.Exists(Path.Combine(_root, "evil.txt")).Should().BeFalse();
    }

    [Fact]
    public async Task Extract_TarLinks_ShouldBeSkipped()
    {
        var tar = Path.Combine(_root, "links.tar");

        await using (var file = File.Create(tar))
        await using (var writer = new TarWriter(file, TarEntryFormat.Pax))
        {
            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.SymbolicLink, "passwd") { LinkName = "/etc/passwd" });
            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.HardLink, "hard") { LinkName = "/etc/shadow" });

            var regular = new PaxTarEntry(TarEntryType.RegularFile, "ok.txt") { DataStream = new MemoryStream("fine"u8.ToArray()) };
            await writer.WriteEntryAsync(regular);
        }

        var skipped = new List<string>();
        var output = Path.Combine(_root, "tarout");

        var written = await ArchiveService.ExtractAsync(tar, ArchiveFormat.Tar, output, OverwritePolicy.Overwrite, _limits, (name, _) => skipped.Add(name), CancellationToken.None);

        written.Should().ContainSingle();
        skipped.Should().BeEquivalentTo(["passwd", "hard"]);
        File.Exists(Path.Combine(output, "passwd")).Should().BeFalse();
    }

    [Fact]
    public async Task Extract_ShouldStopAtTheSizeAndEntryLimits()
    {
        var big = Write("big.txt", new string('x', 10_000));
        var zip = Path.Combine(_root, "bomb.zip");

        await ArchiveService.CreateAsync(ArchiveFormat.Zip, zip, [new ArchiveInput(big, "big.txt")], ArchiveCompressionLevel.SmallestSize, CancellationToken.None);

        var tooBig = () => ArchiveService.ExtractAsync(zip, ArchiveFormat.Zip, Path.Combine(_root, "o1"), OverwritePolicy.Overwrite, new ExtractionLimits(1000, 10), null, CancellationToken.None);

        await tooBig.Should().ThrowAsync<PermanentJobException>().WithMessage("*MaxExtractedBytes*");
        File.Exists(Path.Combine(_root, "o1", "big.txt")).Should().BeFalse("a partly written file is removed");

        var many = Path.Combine(_root, "many.zip");
        var inputs = Enumerable.Range(0, 5).Select(i => new ArchiveInput(Write($"m/{i}.txt", "x"), $"{i}.txt")).ToList();

        await ArchiveService.CreateAsync(ArchiveFormat.Zip, many, inputs, ArchiveCompressionLevel.Fastest, CancellationToken.None);

        var tooMany = () => ArchiveService.ExtractAsync(many, ArchiveFormat.Zip, Path.Combine(_root, "o2"), OverwritePolicy.Overwrite, new ExtractionLimits(1_000_000, 3), null, CancellationToken.None);

        await tooMany.Should().ThrowAsync<PermanentJobException>().WithMessage("*MaxArchiveEntries*");
    }

    [Fact]
    public async Task Extract_ShouldApplyTheOverwritePolicy()
    {
        var source = Write("o/f.txt", "new");
        var zip = Path.Combine(_root, "o.zip");

        await ArchiveService.CreateAsync(ArchiveFormat.Zip, zip, [new ArchiveInput(source, "f.txt")], ArchiveCompressionLevel.Optimal, CancellationToken.None);

        var output = Path.Combine(_root, "target");
        Write("target/f.txt", "old");

        var skipped = new List<string>();
        (await ArchiveService.ExtractAsync(zip, ArchiveFormat.Zip, output, OverwritePolicy.Skip, _limits, (n, _) => skipped.Add(n), CancellationToken.None)).Should().BeEmpty();
        skipped.Should().ContainSingle("f.txt");
        File.ReadAllText(Path.Combine(output, "f.txt")).Should().Be("old");

        var fail = () => ArchiveService.ExtractAsync(zip, ArchiveFormat.Zip, output, OverwritePolicy.Fail, _limits, null, CancellationToken.None);
        await fail.Should().ThrowAsync<PermanentJobException>();

        (await ArchiveService.ExtractAsync(zip, ArchiveFormat.Zip, output, OverwritePolicy.Overwrite, _limits, null, CancellationToken.None)).Should().ContainSingle();
        File.ReadAllText(Path.Combine(output, "f.txt")).Should().Be("new");
    }

    [Fact]
    public async Task Create_GzipFormat_ShouldBeRefusedForSeveralFiles()
    {
        var act = () => ArchiveService.CreateAsync(ArchiveFormat.Gzip, Path.Combine(_root, "x.gz"), [], ArchiveCompressionLevel.Optimal, CancellationToken.None);

        await act.Should().ThrowAsync<PermanentJobException>();
    }

    #endregion
}
