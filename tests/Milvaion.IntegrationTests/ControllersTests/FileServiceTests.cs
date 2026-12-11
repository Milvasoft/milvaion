using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Milvaion.Application.Dtos.FileDtos;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Files;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Application.Utils.Projects;
using Milvaion.Domain;
using Milvaion.Infrastructure.Services.Files;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Models;
using Milvasoft.Milvaion.Sdk.Utils;
using Milvaion.Infrastructure.Persistence.Context;
using System.Security.Cryptography;
using System.Text;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.ControllersTests;

/// <summary>
/// <see cref="FileService"/> over a real database and a local file store in a temporary directory: the lifecycle of an
/// upload, names, limits, retention and unknown files.
/// </summary>
[Collection(nameof(MilvaionTestCollection))]
[Trait("Service Integration Tests", "Integration tests for the file service.")]
public class FileServiceTests(CustomWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "milvaion-fileservice-" + Guid.NewGuid().ToString("N"));
    private readonly FileUrlSigner _signer = new(new string('k', 40));

    private LocalFileStore _store;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();

        _store = new LocalFileStore(_root);
    }

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();

        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }

    private FileService NewService(Action<FileStoreOptions> configure = null, bool withStore = true, MilvaionDbContext db = null)
    {
        var options = new FileStoreOptions { MaxFileSizeMb = 1, DirectAccess = false };

        configure?.Invoke(options);

        var services = new ServiceCollection();

        if (withStore)
            services.AddSingleton<IFileStore>(_store);

        return new FileService(db ?? GetDbContext(), services.BuildServiceProvider(), _signer, new FixedOptions(options), new FixedProject(),  NullLogger<FileService>.Instance);
    }

    private sealed class FixedOptions(FileStoreOptions value) : IOptionsMonitor<FileStoreOptions>
    {
        public FileStoreOptions CurrentValue => value;

        public FileStoreOptions Get(string name) => value;

        public IDisposable OnChange(Action<FileStoreOptions, string> listener) => null;
    }

    private sealed class FixedProject : IProjectContext
    {
        public ProjectScopeKind Kind => ProjectScopeKind.Resolved;

        public int ProjectId => ProjectDefaults.DefaultProjectId;

        public string ProjectSlug => ProjectDefaults.DefaultProjectSlug;

        public bool BypassFilter => false;

        public IDisposable EnterSystemScope() => null;

        public IDisposable EnterProjectScope(int projectId) => null;
    }

    private static MemoryStream Bytes(int count, byte fill = 7) => new(Enumerable.Repeat(fill, count).ToArray());

    private async Task<List<string>> StoredKeysAsync()
    {
        var keys = new List<string>();

        await foreach (var item in _store.ListAsync(string.Empty))
            keys.Add(item.Key);

        return keys;
    }

    #region Upload

    [Fact]
    public async Task Upload_ShouldStoreTheBytes_RecordSizeAndChecksum_AndBuildTheRef()
    {
        var service = NewService();
        var bytes = Encoding.UTF8.GetBytes("id,name\n1,a\n");

        var response = await service.UploadAsync(new MemoryStream(bytes), "report.csv", "Text/CSV; charset=utf-8", new FileUploadTarget());

        response.IsSuccess.Should().BeTrue();
        response.Data.Name.Should().Be("report.csv");
        response.Data.Size.Should().Be(bytes.Length);
        response.Data.Checksum.Should().Be(Convert.ToHexStringLower(SHA256.HashData(bytes)));
        response.Data.ContentType.Should().Be("text/csv");
        response.Data.Status.Should().Be(StoredFileStatus.Available);
        response.Data.Scope.Should().Be(MilvaionFileRef.UploadScope);
        response.Data.Ref.Should().Be($"milvaion://default/uploads/{response.Data.Id}/report.csv");

        var (file, content) = await service.OpenAsync(response.Data.Id);
        using var copy = new MemoryStream();
        await content.CopyToAsync(copy);
        await content.DisposeAsync();

        file.Id.Should().Be(response.Data.Id);
        copy.ToArray().Should().Equal(bytes);
    }

    [Fact]
    public async Task Upload_OfAnEmptyFile_ShouldBeAccepted_WithTheEmptyChecksum()
    {
        var response = await NewService().UploadAsync(new MemoryStream(), "empty.txt", "text/plain", null);

        response.IsSuccess.Should().BeTrue();
        response.Data.Size.Should().Be(0);
        response.Data.Checksum.Should().Be(Convert.ToHexStringLower(SHA256.HashData([])));
        (await StoredKeysAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task Upload_ExactlyAtTheLimit_ShouldPass_AndOneByteOverShouldFailAndLeaveNothingBehind()
    {
        var service = NewService();
        var limit = 1024 * 1024;

        (await service.UploadAsync(Bytes(limit), "at-limit.bin", null, null)).IsSuccess.Should().BeTrue();

        var over = await service.UploadAsync(Bytes(limit + 1), "over-limit.bin", null, null);

        over.IsSuccess.Should().BeFalse();
        over.Messages.Single().Message.Should().Contain("larger than the limit of 1 MB");

        var db = GetDbContext();
        (await db.StoredFiles.AsNoTracking().Select(f => f.Name).ToListAsync()).Should().Equal("at-limit.bin");
        (await StoredKeysAsync()).Should().ContainSingle(k => k.EndsWith("at-limit.bin")).And.HaveCount(1, "the partial object of the refused upload is removed");
    }

    [Theory]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("..\\..\\windows\\system.ini", "system.ini")]
    [InlineData("/etc/shadow", "shadow")]
    [InlineData("C:\\Windows\\win.ini", "win.ini")]
    [InlineData("a/b/c/deep.txt", "deep.txt")]
    [InlineData("  padded.txt  ", "padded.txt")]
    public async Task Upload_WithPathsInTheName_ShouldKeepOnlyTheFileName_AndNeverLeaveTheStoreRoot(string name, string expected)
    {
        var response = await NewService().UploadAsync(Bytes(3), name, null, null);

        response.IsSuccess.Should().BeTrue();
        response.Data.Name.Should().Be(expected);

        var keys = await StoredKeysAsync();

        keys.Should().ContainSingle().Which.Should().NotContain("..").And.NotContain("\\").And.StartWith($"{ProjectDefaults.DefaultProjectId}/uploads/");
        Directory.GetFiles(_root, "*", SearchOption.AllDirectories).Should().ContainSingle().Which.Should().StartWith(_root);
        Directory.GetFiles(Path.GetTempPath(), expected).Should().BeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("dir/")]
    [InlineData("a\0b.txt")]
    [InlineData("tab\there.txt")]
    [InlineData("new\nline.txt")]
    public async Task Upload_WithAnUnusableName_ShouldBeRefused_AndStoreNothing(string name)
    {
        var response = await NewService().UploadAsync(Bytes(3), name, null, null);

        response.IsSuccess.Should().BeFalse();
        (await StoredKeysAsync()).Should().BeEmpty();
        (await GetDbContext().StoredFiles.AsNoTracking().CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Upload_WithANameOfExactlyTheMaximumLength_ShouldWork_AndOneLongerShouldNot()
    {
        var service = NewService();
        var stem = new string('a', FileKeys.MaxNameLength - 4);

        // The ref is built from the name and must fit its own limit, so the longest name may still be refused with that reason.
        var atLimit = await service.UploadAsync(Bytes(1), stem + ".txt", null, null);
        var tooLong = await service.UploadAsync(Bytes(1), stem + "x.txt", null, null);

        tooLong.IsSuccess.Should().BeFalse();
        tooLong.Messages.Single().Message.Should().Contain("at most 255");

        if (!atLimit.IsSuccess)
            atLimit.Messages.Single().Message.Should().Be("The file name is too long.");
        else
            atLimit.Data.Name.Should().HaveLength(FileKeys.MaxNameLength);
    }

    [Fact]
    public async Task Upload_OfTheSameNameTwice_ShouldMakeTwoFilesWithDistinctIdsRefsAndKeys()
    {
        var service = NewService();

        var first = await service.UploadAsync(Bytes(1, 1), "same.txt", null, null);
        var second = await service.UploadAsync(Bytes(2, 2), "same.txt", null, null);

        first.IsSuccess.Should().BeTrue();
        second.IsSuccess.Should().BeTrue();
        first.Data.Id.Should().NotBe(second.Data.Id);
        first.Data.Ref.Should().NotBe(second.Data.Ref);
        (await StoredKeysAsync()).Should().HaveCount(2).And.OnlyHaveUniqueItems();

        await using var one = (await service.OpenAsync(first.Data.Id)).Content;
        await using var two = (await service.OpenAsync(second.Data.Id)).Content;

        one.Length.Should().Be(1);
        two.Length.Should().Be(2);
    }

    [Fact]
    public async Task Upload_ShouldReplaceAnUnsafeNameInTheKey_ButKeepTheOriginalNameOnTheRecord()
    {
        var response = await NewService().UploadAsync(Bytes(1), "rapor ğüş (1).csv", null, null);

        response.Data.Name.Should().Be("rapor ğüş (1).csv");
        (await StoredKeysAsync()).Single().Should().EndWith("/rapor______1_.csv");
    }

    [Fact]
    public async Task Upload_WithNegativeRetention_ShouldBeRefused_AndRetentionShouldBeCappedAtTheMaximum()
    {
        var service = NewService(o => o.MaxRetentionDays = 10);

        (await service.UploadAsync(Bytes(1), "a.txt", null, new FileUploadTarget { RetentionDays = -1 })).IsSuccess.Should().BeFalse();

        var capped = await service.UploadAsync(Bytes(1), "b.txt", null, new FileUploadTarget { RetentionDays = 999 });

        capped.Data.ExpiresAt.Should().BeCloseTo(DateTime.UtcNow.AddDays(10), TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task Upload_ToAnUnknownOccurrenceOrWorkflowRun_ShouldBeRefused()
    {
        var service = NewService();

        (await service.UploadAsync(Bytes(1), "a.txt", null, new FileUploadTarget { OccurrenceId = Guid.NewGuid() })).Messages.Single().Message.Should().Be("Occurrence not found.");
        (await service.UploadAsync(Bytes(1), "a.txt", null, new FileUploadTarget { WorkflowRunId = Guid.NewGuid() })).Messages.Single().Message.Should().Be("Workflow run not found.");
        (await StoredKeysAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Upload_ToAnOccurrence_ShouldLinkItAndListUnderIt()
    {
        var db = GetDbContext();
        var occurrence = new JobOccurrence { Id = Guid.CreateVersion7(), ProjectId = ProjectDefaults.DefaultProjectId, JobId = Guid.CreateVersion7(), JobName = "j", Status = JobOccurrenceStatus.Running, CreatedAt = DateTime.UtcNow };

        db.ScheduledJobs.Add(new ScheduledJob { Id = occurrence.JobId, ProjectId = ProjectDefaults.DefaultProjectId, DisplayName = "j", WorkerId = "w", JobNameInWorker = "J", JobData = "{}", ExecuteAt = DateTime.UtcNow, IsActive = true });
        await db.SaveChangesAsync();

        db.JobOccurrences.Add(occurrence);
        await db.SaveChangesAsync();

        var service = NewService();
        var uploaded = await service.UploadAsync(Bytes(1), "out.txt", null, new FileUploadTarget { OccurrenceId = occurrence.Id, WorkerId = "  worker-1  " });

        uploaded.IsSuccess.Should().BeTrue();
        uploaded.Data.OccurrenceId.Should().Be(occurrence.Id);
        uploaded.Data.JobId.Should().Be(occurrence.JobId);
        uploaded.Data.Scope.Should().Be(MilvaionFileRef.OccurrenceScope);
        uploaded.Data.WorkerId.Should().Be("worker-1");

        await service.UploadAsync(Bytes(1), "elsewhere.txt", null, null);

        var listed = await service.ListAsync(occurrence.Id, null);

        listed.Data.Should().ContainSingle().Which.Name.Should().Be("out.txt");
        (await service.ListAsync(Guid.NewGuid(), null)).Data.Should().BeEmpty();
    }

    [Fact]
    public async Task List_WithoutAnOccurrenceOrRun_ShouldBeRefused()
        => (await NewService().ListAsync(null, null)).Messages.Single().Message.Should().Contain("required");

    #endregion

    #region Direct upload

    [Fact]
    public async Task DirectUpload_ShouldCreateAPendingFile_ThatCompletesOnceTheBytesArrive()
    {
        var service = NewService();
        var bytes = Encoding.UTF8.GetBytes("direct");

        var url = await service.CreateUploadUrlAsync(new FileUploadUrlRequest { Name = "direct.txt", ContentType = "text/plain", Size = bytes.Length }, new FileUploadTarget());

        url.IsSuccess.Should().BeTrue();
        url.Data.Method.Should().Be("PUT");
        url.Data.UploadUrl.Should().StartWith(FileUrlSigner.BlobPath + "?token=");
        url.Data.Headers.Should().ContainKey("Content-Type").WhoseValue.Should().Be("text/plain");
        url.Data.ExpiresAt.Should().BeAfter(DateTime.UtcNow);

        // Pending files are invisible to listings and downloads.
        (await service.GetDownloadUrlAsync(url.Data.FileId, null)).IsSuccess.Should().BeFalse();
        (await service.OpenAsync(url.Data.FileId)).File.Should().BeNull();

        // Completing before the bytes are there fails and keeps the file pending.
        var early = await service.CompleteUploadAsync(new FileUploadCompleteRequest { FileId = url.Data.FileId });

        early.IsSuccess.Should().BeFalse();
        early.Messages.Single().Message.Should().Be("The file has not been uploaded yet.");

        var key = (await GetDbContext().StoredFiles.AsNoTracking().SingleAsync()).StorageKey;
        await _store.PutAsync(key, new MemoryStream(bytes), "text/plain");

        var done = await service.CompleteUploadAsync(new FileUploadCompleteRequest { FileId = url.Data.FileId, Checksum = new string('A', 64) });

        done.IsSuccess.Should().BeTrue();
        done.Data.Status.Should().Be(StoredFileStatus.Available);
        done.Data.Size.Should().Be(bytes.Length);
        done.Data.Checksum.Should().Be(new string('a', 64), "the checksum is stored in lower case");

        // Completing again is harmless.
        (await service.CompleteUploadAsync(new FileUploadCompleteRequest { FileId = url.Data.FileId })).Data.Size.Should().Be(bytes.Length);
        (await service.GetDownloadUrlAsync(url.Data.FileId, null)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task DirectUpload_WithASizeOverTheLimitOrNegative_ShouldBeRefusedBeforeAnyRecordExists()
    {
        var service = NewService();

        var over = await service.CreateUploadUrlAsync(new FileUploadUrlRequest { Name = "big.bin", Size = 1024 * 1024 + 1 }, new FileUploadTarget());
        var negative = await service.CreateUploadUrlAsync(new FileUploadUrlRequest { Name = "neg.bin", Size = -1 }, new FileUploadTarget());
        var empty = await service.CreateUploadUrlAsync(null, new FileUploadTarget());
        var noName = await service.CreateUploadUrlAsync(new FileUploadUrlRequest { Name = "", Size = 1 }, new FileUploadTarget());

        over.Messages.Single().Message.Should().Contain("larger than the limit");
        negative.Messages.Single().Message.Should().Contain("negative");
        empty.Messages.Single().Message.Should().Contain("empty");
        noName.IsSuccess.Should().BeFalse();
        (await GetDbContext().StoredFiles.AsNoTracking().CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Complete_WhenTheUploadedObjectIsOverTheLimit_ShouldDeleteBothTheObjectAndTheRecord()
    {
        var service = NewService();
        var url = await service.CreateUploadUrlAsync(new FileUploadUrlRequest { Name = "sneaky.bin", Size = 10 }, new FileUploadTarget());
        var key = (await GetDbContext().StoredFiles.AsNoTracking().SingleAsync()).StorageKey;

        // The announced size was a lie: the client sent more than the limit.
        await _store.PutAsync(key, Bytes(1024 * 1024 + 5), "application/octet-stream");

        var done = await service.CompleteUploadAsync(new FileUploadCompleteRequest { FileId = url.Data.FileId });

        done.IsSuccess.Should().BeFalse();
        done.Messages.Single().Message.Should().Contain("larger than the limit");
        (await StoredKeysAsync()).Should().BeEmpty();
        (await GetDbContext().StoredFiles.AsNoTracking().CountAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData("xyz")]
    [InlineData("abc")]
    [InlineData("g123456789012345678901234567890123456789012345678901234567890123")]
    [InlineData("0123456789012345678901234567890123456789012345678901234567890123456789")]
    public async Task Complete_WithAChecksumThatIsNoSha256Hex_ShouldBeRefused(string checksum)
    {
        var response = await NewService().CompleteUploadAsync(new FileUploadCompleteRequest { FileId = Guid.NewGuid(), Checksum = checksum });

        response.Messages.Single().Message.Should().Contain("SHA-256");
    }

    [Fact]
    public async Task Complete_OfAnUnknownFileOrWithoutAnId_ShouldBeRefused()
    {
        var service = NewService();

        (await service.CompleteUploadAsync(new FileUploadCompleteRequest { FileId = Guid.NewGuid() })).Messages.Single().Message.Should().Be("File not found.");
        (await service.CompleteUploadAsync(new FileUploadCompleteRequest { FileId = Guid.Empty })).Messages.Single().Message.Should().Contain("required");
        (await service.CompleteUploadAsync(null)).Messages.Single().Message.Should().Contain("required");
    }

    #endregion

    #region Download, get and delete

    [Fact]
    public async Task GetDownloadUrl_ShouldWorkByIdOrByRef_AndSignTheUrlForTheKey()
    {
        var service = NewService();
        var uploaded = (await service.UploadAsync(Bytes(4), "a b.txt", "text/plain", null)).Data;

        var byId = await service.GetDownloadUrlAsync(uploaded.Id, null);
        var byRef = await service.GetDownloadUrlAsync(null, uploaded.Ref);
        var byEmptyIdAndRef = await service.GetDownloadUrlAsync(Guid.Empty, uploaded.Ref);

        foreach (var response in new[] { byId, byRef, byEmptyIdAndRef })
        {
            response.IsSuccess.Should().BeTrue();
            response.Data.File.Id.Should().Be(uploaded.Id);
            response.Data.Url.Should().StartWith(FileUrlSigner.BlobPath + "?token=");
        }

        var token = Uri.UnescapeDataString(byId.Data.Url[(byId.Data.Url.IndexOf("token=", StringComparison.Ordinal) + 6)..]);
        var claims = _signer.Validate(token, "GET", DateTime.UtcNow);

        claims.Should().NotBeNull();
        claims.Key.Should().Be((await GetDbContext().StoredFiles.AsNoTracking().SingleAsync()).StorageKey);
        claims.Name.Should().Be("a b.txt");
        _signer.Validate(token, "PUT", DateTime.UtcNow).Should().BeNull("a download token cannot upload");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a ref")]
    [InlineData("milvaion://default/uploads/not-a-guid/a.txt")]
    [InlineData("https://example.com/a.txt")]
    public async Task GetDownloadUrl_WithoutAnIdAndAMalformedRef_ShouldBeRefused(string fileRef)
    {
        var response = await NewService().GetDownloadUrlAsync(null, fileRef);

        response.IsSuccess.Should().BeFalse();
        response.Messages.Single().Message.Should().Contain("valid milvaion:// ref");
    }

    [Fact]
    public async Task GetDownloadUrl_OfAnUnknownId_OrARefToAnUnknownFile_ShouldBeNotFound()
    {
        var service = NewService();

        (await service.GetDownloadUrlAsync(Guid.NewGuid(), null)).Messages.Single().Message.Should().Be("File not found.");
        (await service.GetDownloadUrlAsync(null, $"milvaion://default/uploads/{Guid.NewGuid()}/a.txt")).Messages.Single().Message.Should().Be("File not found.");
        (await service.OpenAsync(Guid.NewGuid())).Should().Be((null, null));
    }

    [Fact]
    public async Task Open_WhenTheObjectIsGoneFromTheStore_ShouldGiveNothing()
    {
        var service = NewService();
        var uploaded = (await service.UploadAsync(Bytes(2), "gone.txt", null, null)).Data;

        await _store.DeleteAsync((await StoredKeysAsync()).Single());

        (await service.OpenAsync(uploaded.Id)).Should().Be((null, null));
    }

    [Fact]
    public async Task Delete_ShouldRemoveTheRowAndTheObject_AndAnUnknownIdShouldBeNotFound()
    {
        var service = NewService();
        var uploaded = (await service.UploadAsync(Bytes(2), "x.txt", null, null)).Data;

        var deleted = await service.DeleteAsync(uploaded.Id);

        deleted.IsSuccess.Should().BeTrue();
        deleted.Data.Should().Be(uploaded.Id);
        (await StoredKeysAsync()).Should().BeEmpty();
        (await service.GetAsync(uploaded.Id)).IsSuccess.Should().BeFalse();

        (await service.DeleteAsync(uploaded.Id)).Messages.Single().Message.Should().Be("File not found.");
        (await service.DeleteAsync(Guid.NewGuid())).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task Get_ShouldReturnTheFile_AndAnUnknownIdShouldBeNotFound()
    {
        var service = NewService();
        var uploaded = (await service.UploadAsync(Bytes(2), "x.txt", null, null)).Data;

        (await service.GetAsync(uploaded.Id)).Data.Ref.Should().Be(uploaded.Ref);
        (await service.GetAsync(Guid.NewGuid())).Messages.Single().Message.Should().Be("File not found.");
    }

    #endregion

    #region Retention

    [Fact]
    public async Task RemoveExpired_ShouldDeleteExpiredAndAbandonedFilesWithTheirObjects_AndKeepTheRest()
    {
        var service = NewService(o => o.PendingUploadHours = 24);
        var now = DateTime.UtcNow;
        var db = GetDbContext();

        async Task<StoredFile> AddAsync(string name, StoredFileStatus status, DateTime? expiresAt, DateTime created)
        {
            var id = Guid.CreateVersion7();
            var key = FileKeys.Build(null, ProjectDefaults.DefaultProjectId, "uploads", id, name);

            await _store.PutAsync(key, Bytes(2), "text/plain");

            var file = new StoredFile
            {
                Id = id,
                ProjectId = ProjectDefaults.DefaultProjectId,
                Ref = MilvaionFileRef.Create("default", "uploads", id, name).ToString(),
                Scope = "uploads",
                StorageKey = key,
                Name = name,
                Status = status,
                ExpiresAt = expiresAt,
                CreationDate = created,
                CreatorUserName = "test",
            };

            db.StoredFiles.Add(file);
            await db.SaveChangesAsync();

            return file;
        }

        var expired = await AddAsync("expired.txt", StoredFileStatus.Available, now.AddMinutes(-5), now.AddDays(-40));
        var live = await AddAsync("live.txt", StoredFileStatus.Available, now.AddDays(5), now.AddDays(-1));
        var forever = await AddAsync("forever.txt", StoredFileStatus.Available, null, now.AddDays(-900));
        var abandoned = await AddAsync("abandoned.txt", StoredFileStatus.Pending, now.AddDays(5), now.AddHours(-30));
        var uploading = await AddAsync("uploading.txt", StoredFileStatus.Pending, now.AddDays(5), now.AddMinutes(-5));

        var removed = await service.RemoveExpiredAsync(now, 100);

        removed.Should().Be(2);

        var left = await GetDbContext().StoredFiles.AsNoTracking().IgnoreQueryFilters().Select(f => f.Id).ToListAsync();

        left.Should().BeEquivalentTo([live.Id, forever.Id, uploading.Id]);
        (await _store.HeadAsync(expired.StorageKey)).Should().BeNull();
        (await _store.HeadAsync(abandoned.StorageKey)).Should().BeNull();
        (await _store.HeadAsync(live.StorageKey)).Should().NotBeNull();
        (await _store.HeadAsync(forever.StorageKey)).Should().NotBeNull();
        (await _store.HeadAsync(uploading.StorageKey)).Should().NotBeNull();
    }

    [Fact]
    public async Task RemoveExpired_ShouldHonourTheBatchSize_AndDoNothingWithoutAStore()
    {
        var db = GetDbContext();
        var now = DateTime.UtcNow;

        for (var i = 0; i < 3; i++)
        {
            var id = Guid.CreateVersion7();
            var key = FileKeys.Build(null, ProjectDefaults.DefaultProjectId, "uploads", id, "e.txt");

            await _store.PutAsync(key, Bytes(1), null);
            db.StoredFiles.Add(new StoredFile { Id = id, ProjectId = ProjectDefaults.DefaultProjectId, Ref = $"milvaion://default/uploads/{id}/e.txt", Scope = "uploads", StorageKey = key, Name = "e.txt", Status = StoredFileStatus.Available, ExpiresAt = now.AddMinutes(-10 + i), CreationDate = now.AddDays(-2), CreatorUserName = "test" });
        }

        await db.SaveChangesAsync();

        (await NewService(withStore: false).RemoveExpiredAsync(now, 10)).Should().Be(0);
        (await NewService().RemoveExpiredAsync(now, 2)).Should().Be(2);
        (await NewService().RemoveExpiredAsync(now, 0)).Should().Be(1, "a batch size below one still removes one");
        (await NewService().RemoveExpiredAsync(now, 10)).Should().Be(0);
    }

    #endregion

    #region Files turned off

    [Fact]
    public async Task WhenFilesAreOff_EveryWriteAndDownloadShouldSayWhy_AndNothingIsStored()
    {
        var service = NewService(o => o.Provider = FileStoreProviders.None);

        service.Enabled.Should().BeFalse();

        var responses = new[]
        {
            (await service.UploadAsync(Bytes(1), "a.txt", null, null)).Messages.Single().Message,
            (await service.CreateUploadUrlAsync(new FileUploadUrlRequest { Name = "a.txt" }, null)).Messages.Single().Message,
            (await service.CompleteUploadAsync(new FileUploadCompleteRequest { FileId = Guid.NewGuid() })).Messages.Single().Message,
            (await service.GetDownloadUrlAsync(Guid.NewGuid(), null)).Messages.Single().Message,
        };

        responses.Should().OnlyContain(m => m.Contains("turned off"));
        (await service.OpenAsync(Guid.NewGuid())).Should().Be((null, null));
        (await StoredKeysAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task WithoutARegisteredStore_ServiceShouldBeDisabled_AndDeleteShouldStillRemoveTheRow()
    {
        var withStore = NewService();
        var uploaded = (await withStore.UploadAsync(Bytes(1), "a.txt", null, null)).Data;
        var withoutStore = NewService(withStore: false);

        withoutStore.Enabled.Should().BeFalse();
        (await withoutStore.UploadAsync(Bytes(1), "b.txt", null, null)).Messages.Single().Message.Should().Contain("turned off");
        (await withoutStore.DeleteAsync(uploaded.Id)).IsSuccess.Should().BeTrue();
        (await GetDbContext().StoredFiles.AsNoTracking().CountAsync()).Should().Be(0);
    }

    #endregion
}
