using FluentAssertions;
using Milvasoft.Milvaion.Sdk.Models;
using Milvasoft.Milvaion.Sdk.Utils;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Files;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;

namespace Milvaion.UnitTests.WorkerSdkTests;

[Trait("SDK Unit Tests", "Job files edge case unit tests.")]
public sealed class JobFilesEdgeCaseTests : IDisposable
{
    private static readonly Guid _id = Guid.Parse("0193b6a1-7c2e-7d4f-9a1b-2c3d4e5f6a7b");
    private static readonly Guid _other = Guid.Parse("0193b6a1-0000-7d4f-9a1b-2c3d4e5f6a7b");

    private readonly string _temp = Path.Combine(Path.GetTempPath(), "milvaion-jobfiles-" + Guid.NewGuid().ToString("N"));

    public JobFilesEdgeCaseTests() => Directory.CreateDirectory(_temp);

    public void Dispose()
    {
        if (Directory.Exists(_temp))
            Directory.Delete(_temp, true);
    }

    #region SafeFileName

    [Theory]
    [InlineData("report.csv", "report.csv")]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("..\\..\\windows\\system.ini", "system.ini")]
    [InlineData("/abs/path/x.txt", "x.txt")]
    [InlineData("C:\\temp\\a.csv", "a.csv")]
    [InlineData("..", "file")]
    [InlineData("...", "file")]
    [InlineData(".hidden", "hidden")]
    [InlineData("dir/", "file")]
    [InlineData("", "file")]
    [InlineData(null, "file")]
    [InlineData("   ", "file")]
    [InlineData("a\0b.txt", "a_b.txt")]
    [InlineData("a\u0001\u001fb.txt", "a__b.txt")]
    [InlineData("  spaced name.txt  ", "spaced name.txt")]
    public void SafeFileName_ShouldNeverLeaveTheDirectory(string name, string expected)
    {
        var safe = JobFiles.SafeFileName(name);

        safe.Should().Be(expected);
        safe.Should().NotContainAny("/", "\\", "\0");
        Path.GetFileName(safe).Should().Be(safe);
    }

    #endregion

    #region Upload

    [Fact]
    public async Task Upload_ShouldRefuseNullContent_AndBlankNames()
    {
        var files = NewFiles(new Handler()).Files;

        await files.Invoking(f => f.UploadAsync(null, "a.txt")).Should().ThrowAsync<ArgumentNullException>();
        await files.Invoking(f => f.UploadAsync(new MemoryStream([1]), null)).Should().ThrowAsync<ArgumentException>();
        await files.Invoking(f => f.UploadAsync(new MemoryStream([1]), "  ")).Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task Upload_OfAnEmptyStream_ShouldSendZeroBytesWithTheEmptyChecksum()
    {
        var handler = new Handler();
        var (files, _) = NewFiles(handler);

        var stored = await files.UploadAsync(new MemoryStream(), "empty.txt");

        stored.Should().NotBeNull();
        handler.Of("/api/v1/worker-files/upload-url").BodyText.Should().Contain("\"size\":0");
        handler.Of("/api/v1/files/blob").Body.Should().BeEmpty();
        handler.Of("/api/v1/worker-files/complete").BodyText.Should().Contain(Convert.ToHexStringLower(SHA256.HashData([])));
    }

    [Fact]
    public async Task Upload_OfAStreamThatCannotSeek_ShouldSpoolIt_AndSendTheRightLengthAndChecksum()
    {
        var bytes = Encoding.UTF8.GetBytes(new string('x', 200_000));
        var handler = new Handler();
        var (files, _) = NewFiles(handler);

        await files.UploadAsync(new NonSeekableStream(bytes), "big.txt", "text/plain");

        handler.Of("/api/v1/files/blob").Body.Should().Equal(bytes);
        handler.Of("/api/v1/worker-files/upload-url").BodyText.Should().Contain($"\"size\":{bytes.Length}");
        handler.Of("/api/v1/worker-files/complete").BodyText.Should().Contain(Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    [Fact]
    public async Task Upload_OfASeekableStream_ShouldSendOnlyWhatIsLeftFromThePosition()
    {
        var bytes = Encoding.UTF8.GetBytes("HEADERbody");
        var handler = new Handler();
        var (files, _) = NewFiles(handler);
        var stream = new MemoryStream(bytes) { Position = 6 };

        await files.UploadAsync(stream, "body.txt");

        handler.Of("/api/v1/files/blob").Body.Should().Equal(Encoding.UTF8.GetBytes("body"));
        handler.Of("/api/v1/worker-files/upload-url").BodyText.Should().Contain("\"size\":4");
        stream.CanRead.Should().BeTrue("the caller's stream stays open");
    }

    [Fact]
    public async Task Upload_ShouldCarryTheOccurrenceWorkerRetentionAndName_AndPassTraversalNamesToTheServer()
    {
        var occurrence = Guid.NewGuid();
        var handler = new Handler();
        var client = WorkerFilesClient.Create("http://api:5000", "k", handler);

        client.Transfer = new HttpClient(handler);

        var files = new JobFiles(client, occurrence, "worker-9", () => "{}");

        await files.UploadAsync(new MemoryStream([1]), "../../evil.txt", "text/plain", new FileUploadOptions { RetentionDays = 5 });

        var body = handler.Of("/api/v1/worker-files/upload-url").BodyText;
        body.Should().Contain(occurrence.ToString()).And.Contain("worker-9").And.Contain("\"retentionDays\":5").And.Contain("../../evil.txt");
    }

    [Fact]
    public async Task Upload_WithEmptyOccurrenceId_ShouldNotLinkAnOccurrence()
    {
        var handler = new Handler();
        var client = WorkerFilesClient.Create("http://api:5000", "k", handler);

        client.Transfer = new HttpClient(handler);

        await new JobFiles(client, Guid.Empty, "w", () => "{}").UploadAsync(new MemoryStream([1]), "a.bin");

        handler.Of("/api/v1/worker-files/upload-url").BodyText.Should().NotContain("00000000-0000");
    }

    [Fact]
    public async Task Upload_ShouldPassUploadHeadersOtherThanContentType_ToTheStorageService()
    {
        var handler = new Handler { UploadHeaders = new() { ["Content-Type"] = "text/csv", ["x-amz-meta-run"] = "42" } };
        var (files, _) = NewFiles(handler);

        await files.UploadAsync(new MemoryStream([1, 2]), "a.csv", "text/csv");

        var put = handler.Of("/api/v1/files/blob");
        put.ContentType.Should().Be("text/csv");
        put.Headers.Should().Contain(h => h.Key == "x-amz-meta-run" && h.Value == "42");
    }

    [Fact]
    public async Task Upload_RefusedByTheStorageService_ShouldThrow_AndNeverComplete()
    {
        var handler = new Handler { BlobStatus = HttpStatusCode.Forbidden };
        var (files, _) = NewFiles(handler);

        var act = () => files.UploadAsync(new MemoryStream([1]), "a.bin");

        var ex = (await act.Should().ThrowAsync<MilvaionFileException>()).Which;
        ex.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        ex.Message.Should().Contain("403");
        handler.Requests.Should().NotContain(r => r.Path.EndsWith("/complete"));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "<html>proxy error</html>", "text/html")]
    [InlineData(HttpStatusCode.NotFound, "", "application/json")]
    [InlineData(HttpStatusCode.Forbidden, "garbage", "application/json")]
    public async Task ApiErrorsThatAreNotOurs_ShouldNameTheStatus(HttpStatusCode status, string body, string contentType)
    {
        var handler = new Handler { UploadUrlResponse = _ => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, contentType) } };
        var (files, _) = NewFiles(handler);

        var ex = (await files.Invoking(f => f.UploadAsync(new MemoryStream([1]), "a")).Should().ThrowAsync<MilvaionFileException>()).Which;

        ex.StatusCode.Should().Be(status);
        ex.Message.Should().Contain(((int)status).ToString());
    }

    [Fact]
    public async Task UnreachableApi_ShouldBecomeAFileException()
    {
        var handler = new Handler { UploadUrlResponse = _ => throw new HttpRequestException("no route") };
        var (files, _) = NewFiles(handler);

        var ex = (await files.Invoking(f => f.UploadAsync(new MemoryStream([1]), "a")).Should().ThrowAsync<MilvaionFileException>()).Which;

        ex.Message.Should().Contain("could not be reached").And.Contain("no route");
        ex.InnerException.Should().BeOfType<HttpRequestException>();
    }

    [Fact]
    public async Task UploadFile_ShouldUseTheFileNameByDefault_AndFailForAMissingFile()
    {
        var path = Path.Combine(_temp, "data.csv");
        await File.WriteAllTextAsync(path, "a,b\n1,2\n");

        var handler = new Handler();
        var (files, _) = NewFiles(handler);

        await files.UploadFileAsync(path);
        await files.UploadFileAsync(path, "renamed.csv");

        var names = handler.Requests.Where(r => r.Path.EndsWith("/upload-url")).Select(r => r.BodyText).ToList();
        names[0].Should().Contain("\"name\":\"data.csv\"");
        names[1].Should().Contain("\"name\":\"renamed.csv\"");

        await files.Invoking(f => f.UploadFileAsync(Path.Combine(_temp, "missing.csv"))).Should().ThrowAsync<FileNotFoundException>();
    }

    #endregion

    #region URL resolution

    [Theory]
    [InlineData("https://s3.example.com/bucket/key?sig=1", "https://s3.example.com/bucket/key?sig=1")]
    [InlineData("http://other:9000/a", "http://other:9000/a")]
    [InlineData("api/v1/files/blob?token=t", "http://api:5000/api/v1/files/blob?token=t")]
    [InlineData("/api/v1/files/blob?token=t", "http://api:5000/api/v1/files/blob?token=t")]
    public void Resolve_ShouldKeepAbsoluteHttpUrls_AndPutRelativeOnesUnderTheApi(string url, string expected)
        => WorkerFilesClient.Create("http://api:5000/", "k", new Handler()).Resolve(url).ToString().Should().Be(expected);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Resolve_OfNothing_ShouldThrow(string url)
        => FluentActions.Invoking(() => WorkerFilesClient.Create("http://api:5000", "k", new Handler()).Resolve(url)).Should().Throw<MilvaionFileException>().WithMessage("*no URL*");

    [Fact]
    public async Task Download_OfALocalFileUrl_ShouldNotReadTheFileSystem()
    {
        var secret = Path.Combine(_temp, "secret.txt");
        await File.WriteAllTextAsync(secret, "top secret");

        var handler = new Handler { DownloadUrl = new Uri(secret).AbsoluteUri };
        var (files, _) = NewFiles(handler);

        var act = () => files.DownloadAsync($"milvaion://default/runs/{_id}/a.txt");

        await act.Should().ThrowAsync<Exception>();
    }

    #endregion

    #region Download

    [Fact]
    public async Task Download_ShouldAskTheApiForAUrl_AndStreamTheBytes_WithoutTheApiKey()
    {
        var handler = new Handler { Content = Encoding.UTF8.GetBytes("hello") };
        var (files, _) = NewFiles(handler);

        await using var stream = await files.DownloadAsync($"milvaion://default/runs/{_id}/a.txt");
        using var reader = new StreamReader(stream);

        (await reader.ReadToEndAsync()).Should().Be("hello");
        handler.Of("/api/v1/worker-files/download-url").HasApiKey.Should().BeTrue();
        handler.Of("/api/v1/files/blob").HasApiKey.Should().BeFalse();
    }

    [Fact]
    public async Task Download_OfAnExpiredOrUnknownFile_ShouldThrowWithTheStatus()
    {
        var handler = new Handler { BlobStatus = HttpStatusCode.NotFound };
        var (files, _) = NewFiles(handler);

        var ex = (await files.Invoking(f => f.DownloadAsync($"milvaion://default/runs/{_id}/a.txt")).Should().ThrowAsync<MilvaionFileException>()).Which;

        ex.StatusCode.Should().Be(HttpStatusCode.NotFound);
        ex.Message.Should().Contain("404");
    }

    [Fact]
    public async Task Download_OfAFileTheApiDoesNotKnow_ShouldSurfaceTheApiMessage()
    {
        var handler = new Handler { DownloadUrlResponse = _ => new HttpResponseMessage(HttpStatusCode.NotFound) { Content = JsonContent.Create(new { message = "File not found." }) } };
        var (files, _) = NewFiles(handler);

        var ex = (await files.Invoking(f => f.DownloadAsync($"milvaion://default/runs/{_id}/a.txt")).Should().ThrowAsync<MilvaionFileException>()).Which;

        ex.Message.Should().Be("File not found.");
        ex.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("not a ref")]
    [InlineData("milvaion://default/runs/a.csv")]
    [InlineData("https://example.com/a.csv")]
    [InlineData("")]
    [InlineData(null)]
    public async Task GetDownloadUrl_OfAMalformedRef_ShouldFailBeforeAnyRequest(string fileRef)
    {
        var handler = new Handler();
        var (files, _) = NewFiles(handler);

        await files.Invoking(f => f.GetDownloadUrlAsync(fileRef)).Should().ThrowAsync<ArgumentException>();
        await files.Invoking(f => f.DownloadAsync(fileRef)).Should().ThrowAsync<ArgumentException>();
        await files.Invoking(f => f.DownloadToFileAsync(fileRef)).Should().ThrowAsync<ArgumentException>();

        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task DownloadToFile_ShouldCreateMissingDirectories_AndWriteTheBytes()
    {
        var handler = new Handler { Content = [1, 2, 3, 4] };
        var (files, _) = NewFiles(handler);
        var target = Path.Combine(_temp, "a", "b", "c.bin");

        var path = await files.DownloadToFileAsync($"milvaion://default/runs/{_id}/c.bin", target);

        path.Should().Be(target);
        (await File.ReadAllBytesAsync(target)).Should().Equal(1, 2, 3, 4);
    }

    [Fact]
    public async Task DownloadToFile_WithoutAPath_ShouldNeverTrustTheNameTheServerSends()
    {
        var handler = new Handler { FileName = "../../../evil.txt", Content = [9] };
        var (files, _) = NewFiles(handler);

        var path = await files.DownloadToFileAsync($"milvaion://default/runs/{_id}/x.txt");

        try
        {
            Path.GetFileName(path).Should().Be("evil.txt");
            Path.GetFileName(Path.GetDirectoryName(path)).Should().StartWith("milvaion-file-");
            Path.GetDirectoryName(Path.GetDirectoryName(path)).Should().Be(Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar));
            File.Exists(path).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    [Fact]
    public async Task ResolveRefs_ShouldFindRefsInTheJobData_AndKeepSameNamedFilesApart()
    {
        var one = $"milvaion://default/runs/{_id}/data.csv";
        var two = $"milvaion://default/uploads/{_other}/data.csv";
        var handler = new Handler { Content = [7] };
        var client = WorkerFilesClient.Create("http://api:5000", "k", handler);

        client.Transfer = new HttpClient(handler);

        var files = new JobFiles(client, Guid.NewGuid(), "w", () => $$"""{"a":"{{one}}","b":["{{two}}","{{one}}"],"c":"plain"}""");

        var paths = await files.ResolveRefsAsync(directory: _temp);

        paths.Keys.Should().BeEquivalentTo(one, two);
        paths.Values.Should().OnlyHaveUniqueItems().And.OnlyContain(p => p.StartsWith(_temp) && File.Exists(p));
        handler.Requests.Count(r => r.Path.EndsWith("/download-url")).Should().Be(2, "a repeated ref is downloaded once");
    }

    [Fact]
    public async Task ResolveRefs_WithoutRefs_ShouldDoNothing()
    {
        var handler = new Handler();
        var (files, _) = NewFiles(handler);

        (await files.ResolveRefsAsync("no refs here", _temp)).Should().BeEmpty();
        (await files.ResolveRefsAsync(null, _temp)).Should().BeEmpty();
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ResolveRefs_WithATraversalNameInTheRef_ShouldStayInTheDirectory()
    {
        var fileRef = $"milvaion://default/runs/{_id}/..%2F..%2Fevil.txt";
        var handler = new Handler { Content = [1] };
        var (files, _) = NewFiles(handler);

        var paths = await files.ResolveRefsAsync(fileRef, _temp);

        paths.Should().HaveCount(1);
        Path.GetFullPath(paths.Values.Single()).Should().StartWith(_temp + Path.DirectorySeparatorChar);
        Path.GetFileName(paths.Values.Single()).Should().Be("evil.txt");
    }

    #endregion

    #region Not configured

    [Fact]
    public async Task UnavailableFiles_ShouldRefuseEveryCall_WithTheSameExplanation()
    {
        var files = UnavailableJobFiles.Instance;

        files.IsAvailable.Should().BeFalse();

        foreach (var call in new Func<Task>[]
        {
            () => files.UploadAsync(new MemoryStream(), "a"),
            () => files.UploadFileAsync("a"),
            () => files.DownloadAsync("r"),
            () => files.DownloadToFileAsync("r"),
            () => files.ResolveRefsAsync(),
            () => files.GetDownloadUrlAsync("r"),
        })
        {
            (await call.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("Worker:Files:ApiBaseUrl");
        }
    }

    #endregion

    private (JobFiles Files, WorkerFilesClient Client) NewFiles(Handler handler)
    {
        var client = WorkerFilesClient.Create("http://api:5000", "secret-key", handler);

        client.Transfer = new HttpClient(handler);

        return (new JobFiles(client, Guid.NewGuid(), "worker-1", () => "{}"), client);
    }

    private sealed class NonSeekableStream(byte[] bytes) : Stream
    {
        private readonly MemoryStream _inner = new(bytes);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed record Recorded(string Method, string Path, bool HasApiKey, byte[] Body, string ContentType, Dictionary<string, string> Headers)
    {
        public string BodyText => Encoding.UTF8.GetString(Body ?? []);
    }

    /// <summary>Plays the API and the storage service at once.</summary>
    private sealed class Handler : HttpMessageHandler
    {
        private static readonly Guid _fileId = Guid.Parse("0193b6a1-7c2e-7d4f-9a1b-2c3d4e5f6a7b");

        public List<Recorded> Requests { get; } = [];

        public Dictionary<string, string> UploadHeaders { get; init; } = new() { ["Content-Type"] = "application/octet-stream" };

        public HttpStatusCode BlobStatus { get; init; } = HttpStatusCode.OK;

        public byte[] Content { get; init; } = [];

        public string FileName { get; init; } = "a.txt";

        public string DownloadUrl { get; init; } = "api/v1/files/blob?token=t";

        public Func<HttpRequestMessage, HttpResponseMessage> UploadUrlResponse { get; init; }

        public Func<HttpRequestMessage, HttpResponseMessage> DownloadUrlResponse { get; init; }

        public Recorded Of(string path) => Requests.Last(r => r.Path == path);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? null : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value));

            Requests.Add(new Recorded(request.Method.Method, request.RequestUri!.AbsolutePath, request.Headers.Contains("X-ApiKey"), body, request.Content?.Headers.ContentType?.MediaType, headers));

            switch (request.RequestUri.AbsolutePath)
            {
                case "/api/v1/worker-files/upload-url":
                    return UploadUrlResponse?.Invoke(request) ?? Json(new FileUploadUrlResponse { FileId = _fileId, Ref = $"milvaion://default/runs/{_fileId}/a.txt", UploadUrl = "api/v1/files/blob?token=t", Method = "PUT", Headers = UploadHeaders });
                case "/api/v1/worker-files/complete":
                    return Json(new StoredFileInfo { Id = _fileId, Ref = $"milvaion://default/runs/{_fileId}/a.txt", Name = "a.txt", Size = body?.Length ?? 0 });
                case "/api/v1/worker-files/download-url":
                    return DownloadUrlResponse?.Invoke(request) ?? Json(new FileDownloadUrlResponse { File = new StoredFileInfo { Id = _fileId, Name = FileName }, Url = DownloadUrl, ExpiresAt = DateTime.UtcNow.AddMinutes(5) });
                case "/api/v1/files/blob":
                    return request.Method == HttpMethod.Get && BlobStatus == HttpStatusCode.OK ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Content) } : new HttpResponseMessage(BlobStatus);
                default:
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
        }

        private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value, options: GatewayJson.Options) };
    }
}
