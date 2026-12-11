using EmailWorker.Jobs;
using FluentAssertions;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using Moq;
using System.Text;

namespace Milvaion.UnitTests.WorkerTests;

/// <summary>
/// E-mail attachments given as stored files (milvaion://...), such as what a workflow's Write file step returned.
/// </summary>
[Trait("Worker Unit Tests", "Email attachments read from the file store.")]
public class EmailStoredAttachmentTests
{
    private const string _ref = "milvaion://default/runs/0190f6b0-0000-7000-8000-000000000001/orders%202026.xlsx";

    private static Mock<IJobContext> Context(byte[] content, bool available = true)
    {
        var files = new Mock<IJobFiles>();

        files.SetupGet(f => f.IsAvailable).Returns(available);
        files.Setup(f => f.DownloadAsync(_ref, It.IsAny<CancellationToken>())).ReturnsAsync(() => new MemoryStream(content));

        var context = new Mock<IJobContext>();

        context.SetupGet(c => c.Files).Returns(files.Object);
        context.SetupGet(c => c.CancellationToken).Returns(CancellationToken.None);

        return context;
    }

    [Fact]
    public async Task StoredFile_ShouldBecomeTheContent_UnderItsOwnName()
    {
        var attachments = new List<EmailAttachment> { new() { File = _ref } };

        await SendEmailJob.LoadStoredAttachmentsAsync(Context(Encoding.UTF8.GetBytes("id,qty\nA-1,2\n")).Object, attachments);

        attachments[0].FileName.Should().Be("orders 2026.xlsx");
        Encoding.UTF8.GetString(Convert.FromBase64String(attachments[0].ContentBase64)).Should().Be("id,qty\nA-1,2\n");
    }

    [Fact]
    public async Task GivenName_ShouldBeKept()
    {
        var attachments = new List<EmailAttachment> { new() { File = _ref, FileName = "report.xlsx" } };

        await SendEmailJob.LoadStoredAttachmentsAsync(Context([1, 2, 3]).Object, attachments);

        attachments[0].FileName.Should().Be("report.xlsx");
        attachments[0].ContentBase64.Should().Be("AQID");
    }

    [Fact]
    public async Task Base64Attachment_ShouldBeLeftAsItIs()
    {
        var attachments = new List<EmailAttachment> { new() { FileName = "a.txt", ContentBase64 = "aGk=" } };

        await SendEmailJob.LoadStoredAttachmentsAsync(new Mock<IJobContext>().Object, attachments);

        attachments[0].ContentBase64.Should().Be("aGk=");
    }

    [Theory]
    [InlineData(null, null, "no content")]
    [InlineData(null, "aGk=", "FileName")]
    [InlineData("https://example.com/a.pdf", null, "not a file ref")]
    public async Task IncompleteAttachment_ShouldFailForGood(string file, string content, string reason)
    {
        var attachments = new List<EmailAttachment> { new() { File = file, ContentBase64 = content } };

        var act = () => SendEmailJob.LoadStoredAttachmentsAsync(Context([]).Object, attachments);

        (await act.Should().ThrowAsync<PermanentJobException>()).Which.Message.Should().Contain(reason);
    }

    [Fact]
    public async Task WorkerWithoutTheFileStore_ShouldSaySo()
    {
        var act = () => SendEmailJob.LoadStoredAttachmentsAsync(Context([], available: false).Object, [new() { File = _ref }]);

        (await act.Should().ThrowAsync<PermanentJobException>()).Which.Message.Should().Contain("Worker:Files");
    }
}
