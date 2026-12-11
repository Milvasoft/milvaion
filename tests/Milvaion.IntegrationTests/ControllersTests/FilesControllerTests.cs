using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Dtos.FileDtos;
using Milvaion.Application.Interfaces.Files;
using Milvaion.Application.Utils.Constants;
using Milvaion.Application.Utils.PermissionManager;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Milvaion.Sdk.Models;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.ControllersTests;

/// <summary>
/// The files API over HTTP: uploads, downloads, signed URLs, deletion and who may do what.
/// </summary>
[Collection(nameof(MilvaionTestCollection))]
[Trait("Controller Integration Tests", "Integration tests for the files controller.")]
public class FilesControllerTests(CustomWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _baseUrl = $"{GlobalConstant.RoutePrefix}/v1.0/files";

    private IFileStore Store => _factory.Services.GetRequiredService<IFileStore>();

    private FileUrlSigner Signer => _factory.Services.GetRequiredService<FileUrlSigner>();

    public override async Task DisposeAsync()
    {
        // The host keeps its files in a directory of its own: leave it empty.
        foreach (var key in await KeysAsync())
            await Store.DeleteAsync(key);

        await base.DisposeAsync();
    }

    private async Task<List<string>> KeysAsync()
    {
        var keys = new List<string>();

        await foreach (var item in Store.ListAsync(string.Empty))
            keys.Add(item.Key);

        return keys;
    }

    private async Task<HttpClient> AdminAsync()
    {
        await SeedRootUserAndSuperAdminRoleAsync();

        return await _factory.CreateClient().LoginAsync();
    }

    private async Task<HttpClient> UserWithAsync(string userName, params string[] permissions)
    {
        await SeedUserWithPermissionsAsync(userName, permissions: permissions);

        return await _factory.CreateClient().LoginAsync(userName);
    }

    private static HttpRequestMessage Upload(string fileName, byte[] bytes, string contentType = "text/plain", Dictionary<string, string> fields = null, string fieldName = "file")
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);

        file.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        form.Add(file, fieldName, fileName);

        foreach (var (key, value) in fields ?? [])
            form.Add(new StringContent(value), key);

        return new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/upload") { Content = form };
    }

    private static async Task<Response<T>> ReadAsync<T>(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<Response<T>>();

    private async Task<StoredFileDto> UploadAsAdminAsync(HttpClient admin, string name = "report.txt", string content = "hello", string contentType = "text/plain")
    {
        var response = await admin.SendAsync(Upload(name, Encoding.UTF8.GetBytes(content), contentType));
        var body = await ReadAsync<StoredFileDto>(response);

        body.IsSuccess.Should().BeTrue(await response.Content.ReadAsStringAsync());

        return body.Data;
    }

    #region Upload and download

    [Fact]
    public async Task Upload_ThenDownload_ShouldReturnTheSameBytes_AsAnAttachment_WithHardenedHeaders()
    {
        var admin = await AdminAsync();
        var bytes = Encoding.UTF8.GetBytes("<html><script>alert(1)</script></html>");

        var uploaded = await ReadAsync<StoredFileDto>(await admin.SendAsync(Upload("page.html", bytes, "text/html")));

        uploaded.IsSuccess.Should().BeTrue();
        uploaded.Data.Size.Should().Be(bytes.Length);
        uploaded.Data.Checksum.Should().Be(Convert.ToHexStringLower(SHA256.HashData(bytes)));
        uploaded.Data.Ref.Should().StartWith("milvaion://default/uploads/").And.EndWith("/page.html");

        var download = await admin.GetAsync($"{_baseUrl}/download?fileId={uploaded.Data.Id}");

        download.StatusCode.Should().Be(HttpStatusCode.OK);
        (await download.Content.ReadAsByteArrayAsync()).Should().Equal(bytes);
        download.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");
        download.Content.Headers.ContentDisposition.FileName.Should().Contain("page.html");
        download.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        download.Headers.GetValues("Content-Security-Policy").Should().ContainSingle().Which.Should().Contain("default-src 'none'").And.Contain("sandbox");
    }

    [Fact]
    public async Task Download_ByRef_ShouldWork_AndGetFileAndListShouldShowIt()
    {
        var admin = await AdminAsync();
        var file = await UploadAsAdminAsync(admin, "by-ref.txt", "ref content");

        var byRef = await admin.GetAsync($"{_baseUrl}/download?ref={Uri.EscapeDataString(file.Ref)}");
        var single = await ReadAsync<StoredFileDto>(await admin.GetAsync($"{_baseUrl}/file?fileId={file.Id}"));

        byRef.StatusCode.Should().Be(HttpStatusCode.OK);
        (await byRef.Content.ReadAsStringAsync()).Should().Be("ref content");
        single.Data.Name.Should().Be("by-ref.txt");
    }

    [Fact]
    public async Task DownloadUrl_ShouldBeAnonymouslyUsable_ForItsKeyOnly()
    {
        var admin = await AdminAsync();
        var file = await UploadAsAdminAsync(admin, "signed.txt", "signed content");

        var url = await ReadAsync<FileDownloadUrlResponse>(await admin.GetAsync($"{_baseUrl}/download/url?fileId={file.Id}"));

        url.IsSuccess.Should().BeTrue();
        url.Data.File.Id.Should().Be(file.Id);

        using var anonymous = _factory.CreateClient();
        var content = await anonymous.GetAsync(url.Data.Url);

        content.StatusCode.Should().Be(HttpStatusCode.OK);
        (await content.Content.ReadAsStringAsync()).Should().Be("signed content");
        content.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
    }

    [Theory]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("..\\..\\boot.ini", "boot.ini")]
    [InlineData("/etc/hosts", "hosts")]
    [InlineData("C:\\Windows\\system32\\cmd.exe", "cmd.exe")]
    public async Task Upload_WithAPathInTheFileName_ShouldStoreOnlyTheFileName(string name, string expected)
    {
        var admin = await AdminAsync();

        var response = await ReadAsync<StoredFileDto>(await admin.SendAsync(Upload(name, [1, 2, 3])));

        response.IsSuccess.Should().BeTrue();
        response.Data.Name.Should().Be(expected);
        response.Data.Ref.Should().NotContain("..").And.EndWith($"/{expected}");

        var keys = await KeysAsync();

        keys.Should().ContainSingle().Which.Should().NotContain("..").And.NotContain("\\");
    }

    [Fact]
    public async Task Upload_OfAnEmptyFile_ShouldEitherBeStoredAsEmpty_OrBeRefusedCleanly()
    {
        var admin = await AdminAsync();

        var response = await admin.SendAsync(Upload("empty.txt", []));

        if (response.IsSuccessStatusCode)
        {
            var body = await ReadAsync<StoredFileDto>(response);

            if (body.IsSuccess)
            {
                body.Data.Size.Should().Be(0);

                var download = await admin.GetAsync($"{_baseUrl}/download?fileId={body.Data.Id}");

                download.StatusCode.Should().Be(HttpStatusCode.OK);
                (await download.Content.ReadAsByteArrayAsync()).Should().BeEmpty();
            }
        }
        else
        {
            response.StatusCode.Should().BeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.UnprocessableEntity);
        }
    }

    [Fact]
    public async Task Upload_WithoutTheFileField_ShouldBeRefused_AndStoreNothing()
    {
        var admin = await AdminAsync();

        var response = await admin.SendAsync(Upload("a.txt", [1], fieldName: "document"));

        if (response.IsSuccessStatusCode)
            (await ReadAsync<StoredFileDto>(response)).IsSuccess.Should().BeFalse();
        else
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        await foreach (var _ in Store.ListAsync(string.Empty))
            Assert.Fail("Nothing may be stored.");
    }

    [Fact]
    public async Task Upload_WithNegativeRetention_ToAnUnknownOccurrence_OrAnUnknownRun_ShouldBeRefused()
    {
        var admin = await AdminAsync();

        foreach (var fields in new[]
        {
            new Dictionary<string, string> { ["retentionDays"] = "-3" },
            new Dictionary<string, string> { ["occurrenceId"] = Guid.NewGuid().ToString() },
            new Dictionary<string, string> { ["workflowRunId"] = Guid.NewGuid().ToString() },
        })
        {
            var response = await admin.SendAsync(Upload("a.txt", [1], fields: fields));

            if (response.IsSuccessStatusCode)
                (await ReadAsync<StoredFileDto>(response)).IsSuccess.Should().BeFalse();
        }

        await foreach (var _ in Store.ListAsync(string.Empty))
            Assert.Fail("Nothing may be stored.");
    }

    [Fact]
    public async Task Upload_OfTheSameNameTwice_ShouldKeepBothFiles()
    {
        var admin = await AdminAsync();

        var first = await UploadAsAdminAsync(admin, "dup.txt", "one");
        var second = await UploadAsAdminAsync(admin, "dup.txt", "two");

        first.Id.Should().NotBe(second.Id);
        (await admin.GetStringAsync($"{_baseUrl}/download?fileId={first.Id}")).Should().Be("one");
        (await admin.GetStringAsync($"{_baseUrl}/download?fileId={second.Id}")).Should().Be("two");
    }

    #endregion

    #region Unknown files

    [Fact]
    public async Task Download_OfUnknownFiles_ShouldBeNotFound()
    {
        var admin = await AdminAsync();

        (await admin.GetAsync($"{_baseUrl}/download?fileId={Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await admin.GetAsync($"{_baseUrl}/download?ref={Uri.EscapeDataString($"milvaion://default/uploads/{Guid.NewGuid()}/a.txt")}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await admin.GetAsync($"{_baseUrl}/download?ref=garbage")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await admin.GetAsync($"{_baseUrl}/download")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Download_WhenTheObjectIsMissingFromTheStore_ShouldBeNotFound()
    {
        var admin = await AdminAsync();
        var file = await UploadAsAdminAsync(admin);

        foreach (var key in await KeysAsync())
            await Store.DeleteAsync(key);

        (await admin.GetAsync($"{_baseUrl}/download?fileId={file.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task GetFile_DownloadUrl_AndList_ShouldReportUnknownFilesAsErrors()
    {
        var admin = await AdminAsync();

        (await ReadAsync<StoredFileDto>(await admin.GetAsync($"{_baseUrl}/file?fileId={Guid.NewGuid()}"))).IsSuccess.Should().BeFalse();
        (await ReadAsync<FileDownloadUrlResponse>(await admin.GetAsync($"{_baseUrl}/download/url?fileId={Guid.NewGuid()}"))).IsSuccess.Should().BeFalse();
        (await ReadAsync<List<StoredFileDto>>(await admin.GetAsync($"{_baseUrl}"))).IsSuccess.Should().BeFalse("a list needs an occurrence or a run");
        (await ReadAsync<List<StoredFileDto>>(await admin.GetAsync($"{_baseUrl}?occurrenceId={Guid.NewGuid()}"))).Data.Should().BeEmpty();
    }

    [Fact]
    public async Task Delete_ShouldRemoveTheFileAndItsBytes_AndASecondDeleteShouldFail()
    {
        var admin = await AdminAsync();
        var file = await UploadAsAdminAsync(admin);

        var deleted = await ReadAsync<Guid>(await admin.DeleteAsync($"{_baseUrl}/file?fileId={file.Id}"));

        deleted.IsSuccess.Should().BeTrue();
        (await admin.GetAsync($"{_baseUrl}/download?fileId={file.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ReadAsync<Guid>(await admin.DeleteAsync($"{_baseUrl}/file?fileId={file.Id}"))).IsSuccess.Should().BeFalse();
        (await ReadAsync<Guid>(await admin.DeleteAsync($"{_baseUrl}/file?fileId={Guid.NewGuid()}"))).IsSuccess.Should().BeFalse();

        await foreach (var _ in Store.ListAsync(string.Empty))
            Assert.Fail("The bytes must be deleted with the file.");
    }

    #endregion

    #region Direct upload with a signed URL

    [Fact]
    public async Task SignedUpload_ShouldRoundTrip_FromUrlToPutToCompleteToDownload()
    {
        var admin = await AdminAsync();
        var bytes = Encoding.UTF8.GetBytes("direct upload content");

        var started = await ReadAsync<FileUploadUrlResponse>(await admin.PostAsJsonAsync($"{_baseUrl}/upload/url", new FileUploadUrlRequest { Name = "direct.txt", ContentType = "text/plain", Size = bytes.Length }));

        started.IsSuccess.Should().BeTrue();
        started.Data.Method.Should().Be("PUT");

        using var anonymous = _factory.CreateClient();
        var put = await anonymous.PutAsync(started.Data.UploadUrl, new ByteArrayContent(bytes));

        put.StatusCode.Should().Be(HttpStatusCode.OK);

        var checksum = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var completed = await ReadAsync<StoredFileDto>(await admin.PostAsJsonAsync($"{_baseUrl}/upload/complete", new FileUploadCompleteRequest { FileId = started.Data.FileId, Checksum = checksum }));

        completed.IsSuccess.Should().BeTrue();
        completed.Data.Size.Should().Be(bytes.Length);
        completed.Data.Checksum.Should().Be(checksum);
        (await admin.GetStringAsync($"{_baseUrl}/download?fileId={started.Data.FileId}")).Should().Be("direct upload content");
    }

    [Fact]
    public async Task SignedUpload_CompletedBeforeTheBytesArrive_ShouldBeRefused_AndStayInvisible()
    {
        var admin = await AdminAsync();

        var started = await ReadAsync<FileUploadUrlResponse>(await admin.PostAsJsonAsync($"{_baseUrl}/upload/url", new FileUploadUrlRequest { Name = "late.txt", Size = 4 }));
        var early = await ReadAsync<StoredFileDto>(await admin.PostAsJsonAsync($"{_baseUrl}/upload/complete", new FileUploadCompleteRequest { FileId = started.Data.FileId }));

        early.IsSuccess.Should().BeFalse();
        (await admin.GetAsync($"{_baseUrl}/download?fileId={started.Data.FileId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task SignedUpload_WithInvalidInput_ShouldBeRefused()
    {
        var admin = await AdminAsync();

        (await ReadAsync<FileUploadUrlResponse>(await admin.PostAsJsonAsync($"{_baseUrl}/upload/url", new FileUploadUrlRequest { Name = "", Size = 1 }))).IsSuccess.Should().BeFalse();
        (await ReadAsync<FileUploadUrlResponse>(await admin.PostAsJsonAsync($"{_baseUrl}/upload/url", new FileUploadUrlRequest { Name = "a.txt", Size = -5 }))).IsSuccess.Should().BeFalse();
        (await ReadAsync<FileUploadUrlResponse>(await admin.PostAsJsonAsync($"{_baseUrl}/upload/url", new FileUploadUrlRequest { Name = "a.txt", OccurrenceId = Guid.NewGuid() }))).IsSuccess.Should().BeFalse();
        (await ReadAsync<StoredFileDto>(await admin.PostAsJsonAsync($"{_baseUrl}/upload/complete", new FileUploadCompleteRequest { FileId = Guid.NewGuid() }))).IsSuccess.Should().BeFalse();
        (await ReadAsync<StoredFileDto>(await admin.PostAsJsonAsync($"{_baseUrl}/upload/complete", new FileUploadCompleteRequest { FileId = Guid.NewGuid(), Checksum = "nothex" }))).IsSuccess.Should().BeFalse();
    }

    #endregion

    #region Blob endpoint (token is the authorization)

    [Fact]
    public async Task Blob_WithoutAValidToken_ShouldBeForbidden()
    {
        using var anonymous = _factory.CreateClient();

        var good = Signer.CreateUrl("GET", "1/uploads/x/a.txt", DateTime.UtcNow.AddMinutes(5));
        var tampered = good[..^3] + (good[^3] == 'A' ? "BBB" : "AAA");
        var expired = Signer.CreateUrl("GET", "1/uploads/x/a.txt", DateTime.UtcNow.AddMinutes(-1));
        var uploadToken = Signer.CreateUrl("PUT", "1/uploads/x/a.txt", DateTime.UtcNow.AddMinutes(5));

        foreach (var url in new[] { $"{_baseUrl}/blob", $"{_baseUrl}/blob?token=", $"{_baseUrl}/blob?token=garbage", tampered, expired, uploadToken })
            (await anonymous.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.Forbidden, url);

        (await anonymous.PutAsync(good, new ByteArrayContent([1]))).StatusCode.Should().Be(HttpStatusCode.Forbidden, "a download token cannot upload");
        (await anonymous.PutAsync($"{_baseUrl}/blob?token=garbage", new ByteArrayContent([1]))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Blob_WithAValidTokenForAnObjectThatDoesNotExist_ShouldBeNotFound()
    {
        using var anonymous = _factory.CreateClient();

        (await anonymous.GetAsync(Signer.CreateUrl("GET", "1/uploads/none/none.txt", DateTime.UtcNow.AddMinutes(5)))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Blob_Put_ClaimingMoreThanTheLimit_ShouldBeRefusedWithoutStoringAnything()
    {
        using var anonymous = _factory.CreateClient();
        var url = Signer.CreateUrl("PUT", "1/uploads/big/big.bin", DateTime.UtcNow.AddMinutes(5));

        var response = await anonymous.PutAsync(url, new ClaimedLengthContent(1_200_000_000));

        response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        (await Store.HeadAsync("1/uploads/big/big.bin")).Should().BeNull();
    }

    #endregion

    #region Permissions

    [Fact]
    public async Task EveryEndpoint_ShouldRequireSignIn()
    {
        using var anonymous = _factory.CreateClient();

        foreach (var (method, path) in Endpoints())
        {
            // The upload takes a multipart form; any other body does not reach it at all.
            var request = path == "upload" ? Upload("a.txt", [1]) : new HttpRequestMessage(method, $"{_baseUrl}/{path}");
            var response = await anonymous.SendAsync(request);

            response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, $"{method} {path} answered {await response.Content.ReadAsStringAsync()}");
        }
    }

    [Fact]
    public async Task AnApiRequestNoEndpointTakes_ShouldGet404_NotTheDashboardPage()
    {
        using var anonymous = _factory.CreateClient();

        // The upload refuses a body that is not a multipart form, and the dashboard's catch-all must not answer instead.
        var wrongBody = await anonymous.PostAsync($"{_baseUrl}/upload", JsonContent.Create(new { }));
        var unknown = await anonymous.GetAsync($"{GlobalConstant.RoutePrefix}/v1.0/no-such-endpoint");

        foreach (var response in new[] { wrongBody, unknown })
        {
            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await response.Content.ReadAsStringAsync()).Should().NotContain("<!doctype html", "an API client must not get the dashboard's page");
        }
    }

    [Fact]
    public async Task EveryEndpoint_ShouldRefuseAUserWithoutPermissions()
    {
        var nobody = await UserWithAsync("nopermissionuser");

        foreach (var (method, path) in Endpoints())
        {
            var request = path == "upload" ? Upload("a.txt", [1]) : new HttpRequestMessage(method, $"{_baseUrl}/{path}") { Content = JsonContent.Create(new { }) };

            (await nobody.SendAsync(request)).StatusCode.Should().Be(HttpStatusCode.Forbidden, $"{method} {path}");
        }
    }

    [Theory]
    [InlineData("ScheduledJobManagement.Detail")]
    [InlineData("WorkflowManagement.Detail")]
    public async Task ADetailUser_ShouldReadFiles_ButNotUploadOrDelete(string permission)
    {
        var admin = await AdminAsync();
        var file = await UploadAsAdminAsync(admin, "readable.txt", "secret");

        {
            var reader = await UserWithAsync("reader", permission);

            (await reader.GetAsync($"{_baseUrl}/file?fileId={file.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
            (await reader.GetAsync($"{_baseUrl}/download?fileId={file.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
            (await reader.GetAsync($"{_baseUrl}/download/url?fileId={file.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
            (await reader.SendAsync(Upload("nope.txt", [1]))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await reader.PostAsJsonAsync($"{_baseUrl}/upload/url", new FileUploadUrlRequest { Name = "nope.txt" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await reader.DeleteAsync($"{_baseUrl}/file?fileId={file.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        (await admin.GetAsync($"{_baseUrl}/file?fileId={file.Id}")).StatusCode.Should().Be(HttpStatusCode.OK, "the file survived the refused deletes");
    }

    [Theory]
    [InlineData("ScheduledJobManagement.Create")]
    [InlineData("ScheduledJobManagement.Update")]
    [InlineData("ScheduledJobManagement.Trigger")]
    [InlineData("WorkflowManagement.Create")]
    [InlineData("WorkflowManagement.Update")]
    [InlineData("WorkflowManagement.Trigger")]
    public async Task AnUploaderUser_ShouldUpload_ButNotReadBackOrDelete(string permission)
    {
        var uploader = await UserWithAsync("uploader", permission);

        var uploaded = await ReadAsync<StoredFileDto>(await uploader.SendAsync(Upload("mine.txt", [1, 2])));

        uploaded.IsSuccess.Should().BeTrue();
        (await uploader.GetAsync($"{_baseUrl}/file?fileId={uploaded.Data.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await uploader.GetAsync($"{_baseUrl}/download?fileId={uploaded.Data.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await uploader.DeleteAsync($"{_baseUrl}/file?fileId={uploaded.Data.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("ScheduledJobManagement.Delete")]
    [InlineData("WorkflowManagement.Delete")]
    public async Task ADeleteUser_ShouldDelete_ButNotReadOrUpload(string permission)
    {
        var admin = await AdminAsync();
        var file = await UploadAsAdminAsync(admin);
        var deleter = await UserWithAsync("deleter", permission);

        (await deleter.GetAsync($"{_baseUrl}/download?fileId={file.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await deleter.SendAsync(Upload("x.txt", [1]))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ReadAsync<Guid>(await deleter.DeleteAsync($"{_baseUrl}/file?fileId={file.Id}"))).IsSuccess.Should().BeTrue();
        (await admin.GetAsync($"{_baseUrl}/download?fileId={file.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static IEnumerable<(HttpMethod Method, string Path)> Endpoints()
    {
        yield return (HttpMethod.Get, "");
        yield return (HttpMethod.Get, "file");
        yield return (HttpMethod.Post, "upload");
        yield return (HttpMethod.Post, "upload/url");
        yield return (HttpMethod.Post, "upload/complete");
        yield return (HttpMethod.Get, "download/url");
        yield return (HttpMethod.Get, "download");
        yield return (HttpMethod.Delete, "file");
    }

    #endregion

    /// <summary>A body that announces a length it never sends, to try the size check before any byte is read.</summary>
    private sealed class ClaimedLengthContent(long length) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext context) => Task.CompletedTask;

        protected override bool TryComputeLength(out long value)
        {
            value = length;

            return true;
        }
    }
}
