using FluentAssertions;
using Milvasoft.Milvaion.Sdk.Models;
using Milvasoft.Milvaion.Sdk.Utils;
using Milvasoft.Milvaion.Sdk.Worker.Attributes;
using Milvasoft.Milvaion.Sdk.Worker.Core;
using Milvasoft.Milvaion.Sdk.Worker.Files;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Utils;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;

namespace Milvaion.UnitTests.WorkerSdkTests;

[Trait("SDK Unit Tests", "File ref unit tests.")]
public class MilvaionFileRefTests
{
    private static readonly Guid _id = Guid.Parse("0193b6a1-7c2e-7d4f-9a1b-2c3d4e5f6a7b");

    [Fact]
    public void Create_ShouldFormatAndParseBack()
    {
        var fileRef = MilvaionFileRef.Create("default", MilvaionFileRef.RunScope, _id, "my report.csv");

        fileRef.ToString().Should().Be($"milvaion://default/runs/{_id}/my%20report.csv");

        MilvaionFileRef.Parse(fileRef.ToString()).Should().Be(fileRef);
    }

    [Theory]
    [InlineData("milvaion://default/runs/report.csv")]
    [InlineData("milvaion://default/runs/not-a-guid/a.csv")]
    [InlineData("milvaion://Bad_Slug/runs/0193b6a1-7c2e-7d4f-9a1b-2c3d4e5f6a7b/a.csv")]
    [InlineData("https://default/runs/0193b6a1-7c2e-7d4f-9a1b-2c3d4e5f6a7b/a.csv")]
    [InlineData("milvaion://default/runs/00000000-0000-0000-0000-000000000000/a.csv")]
    [InlineData("milvaion://default/runs/0193b6a1-7c2e-7d4f-9a1b-2c3d4e5f6a7b/")]
    [InlineData("")]
    [InlineData(null)]
    public void TryParse_ShouldRefuseMalformedRefs(string value)
    {
        MilvaionFileRef.TryParse(value, out _).Should().BeFalse();
        FluentActions.Invoking(() => MilvaionFileRef.Parse(value)).Should().Throw<FormatException>();
    }

    [Fact]
    public void TryParse_ShouldAcceptUppercaseSchemeAndSlug()
    {
        MilvaionFileRef.TryParse($"MILVAION://Default/RUNS/{_id}/A.csv", out var fileRef).Should().BeTrue();

        fileRef.Project.Should().Be("default");
        fileRef.Scope.Should().Be("runs");
        fileRef.Name.Should().Be("A.csv");
    }

    [Fact]
    public void Create_ShouldRefuseBadParts()
    {
        FluentActions.Invoking(() => MilvaionFileRef.Create("Bad Slug", "runs", _id, "a")).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => MilvaionFileRef.Create("p", "runs", Guid.Empty, "a")).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => MilvaionFileRef.Create("p", "runs", _id, " ")).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void FindAll_ShouldReturnDistinctRefs_InJson()
    {
        var other = Guid.Parse("0193b6a1-0000-7d4f-9a1b-2c3d4e5f6a7b");
        var json = $$"""{"a":"milvaion://p/runs/{{_id}}/a.csv","b":["milvaion://p/runs/{{_id}}/a.csv","milvaion://p/uploads/{{other}}/b%20c.txt"],"c":"milvaion://broken"}""";

        var refs = MilvaionFileRef.FindAll(json);

        refs.Select(r => r.Id).Should().Equal(_id, other);
        refs[1].Name.Should().Be("b c.txt");
        MilvaionFileRef.FindAll(null).Should().BeEmpty();
    }
}

[Trait("SDK Unit Tests", "Job files unit tests.")]
public class JobFilesTests
{
    [Fact]
    public void Settings_ShouldFallBack_ToTheGatewayAddressAndKey()
    {
        var options = new WorkerOptions { Http = new() { BaseUrl = "https://api.example.com/", ApiKey = "k1" } };

        options.Files.Resolve(options).Should().Be(("https://api.example.com", "k1"));

        options.Files = new WorkerFileSettings { ApiBaseUrl = "http://files:5000", ApiKey = "k2" };
        options.Files.Resolve(options).Should().Be(("http://files:5000", "k2"));

        new WorkerFileSettings { ApiBaseUrl = "ftp://x", ApiKey = "k" }.Resolve(new WorkerOptions()).Should().Be(((string)null, (string)null));
        new WorkerFileSettings { ApiBaseUrl = "https://x" }.Resolve(new WorkerOptions()).Should().Be(((string)null, (string)null));
    }

    [Fact]
    public void Context_ShouldExplainWhatToSet_WhenFilesAreNotConfigured()
    {
        var context = new JobContext(Guid.NewGuid(), null, "w", null, null, null, CancellationToken.None);

        context.Files.IsAvailable.Should().BeFalse();
        FluentActions.Awaiting(() => context.Files.DownloadAsync("milvaion://p/runs/x/a")).Should().ThrowAsync<InvalidOperationException>().GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Upload_ShouldAskForAUrl_PutTheBytes_WithoutTheApiKey_AndComplete()
    {
        var fileId = Guid.NewGuid();
        var fileRef = $"milvaion://default/runs/{fileId}/a.csv";
        var bytes = Encoding.UTF8.GetBytes("id\n1\n");
        var handler = new RecordingHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/worker-files/upload-url" => Json(new FileUploadUrlResponse { FileId = fileId, Ref = fileRef, UploadUrl = "api/v1/files/blob?token=t", Method = "PUT", Headers = new() { ["Content-Type"] = "text/csv" } }),
            "/api/v1/files/blob" => new HttpResponseMessage(HttpStatusCode.OK),
            "/api/v1/worker-files/complete" => Json(new StoredFileInfo { Id = fileId, Ref = fileRef, Name = "a.csv", Size = bytes.Length }),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        });

        var client = WorkerFilesClient.Create("http://api:5000", "secret-key", handler);
        client.Transfer = new HttpClient(handler);

        var files = new JobFiles(client, Guid.NewGuid(), "worker-1", () => "{}");

        var stored = await files.UploadAsync(new MemoryStream(bytes), "a.csv", "text/csv");

        stored.Ref.Should().Be(fileRef);
        handler.Requests.Select(r => r.Path).Should().Equal("/api/v1/worker-files/upload-url", "/api/v1/files/blob", "/api/v1/worker-files/complete");

        var put = handler.Requests[1];
        put.Method.Should().Be("PUT");
        put.HasApiKey.Should().BeFalse("the transfer must never carry the API key");
        put.Body.Should().Equal(bytes);
        put.ContentType.Should().Be("text/csv");

        handler.Requests[0].HasApiKey.Should().BeTrue();
        handler.Requests[2].BodyText.Should().Contain(Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    [Fact]
    public async Task Api_ShouldSurfaceTheErrorMessage()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { message = "Files are disabled." }) });
        var files = new JobFiles(WorkerFilesClient.Create("http://api:5000", "k", handler), Guid.NewGuid(), "w", () => "{}");

        var act = () => files.UploadAsync(new MemoryStream([1]), "a.bin");

        (await act.Should().ThrowAsync<MilvaionFileException>()).Which.Message.Should().Be("Files are disabled.");
    }

    [Fact]
    public void Schema_ShouldCarryTheFileHint()
    {
        var schema = JobDataTypeHelper.GenerateSchema(typeof(ImportData));
        var properties = (Dictionary<string, object>)schema["properties"];

        var hint = (Dictionary<string, object>)((Dictionary<string, object>)properties["sourceFile"])[JobDataTypeHelper.FileHintKeyword];
        hint["accept"].Should().Be(".csv");
        hint["maxSizeMb"].Should().Be(5);

        ((Dictionary<string, object>)properties["other"]).Should().NotContainKey(JobDataTypeHelper.FileHintKeyword);
    }

    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value, options: GatewayJson.Options) };

    private sealed class ImportData
    {
        [FileInput(Accept = ".csv", MaxSizeMb = 5)]
        public string SourceFile { get; set; }

        public string Other { get; set; }
    }

    private sealed record Recorded(string Method, string Path, bool HasApiKey, byte[] Body, string ContentType)
    {
        public string BodyText => Encoding.UTF8.GetString(Body ?? []);
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Recorded> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? null : await request.Content.ReadAsByteArrayAsync(cancellationToken);

            Requests.Add(new Recorded(request.Method.Method, request.RequestUri!.AbsolutePath, request.Headers.Contains("X-ApiKey"), body, request.Content?.Headers.ContentType?.MediaType));

            return respond(request);
        }
    }
}
