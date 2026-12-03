using FluentAssertions;
using HttpWorker.Jobs;

namespace Milvaion.UnitTests.WorkerTests;

/// <summary>
/// MLV-WRK-03: URLs written to the occurrence log carry neither user info nor query values. Their URL-encoded form would
/// not be recognized by the secret masker.
/// </summary>
[Trait("Worker Unit Tests", "HttpWorker log redaction.")]
public class HttpWorkerLogRedactionTests
{
    [Fact]
    public void Describe_ShouldDropUserInfoAndQueryValues()
    {
        var described = HttpRequestSenderJob.Describe(new HttpJobData(), "https://user:p%40ss@api.example.com/v1/items?token=ab%2Bc%2Fd%3De&page=2");

        described.Should().Be("https://api.example.com/v1/items?token=***&page=***");
    }

    [Fact]
    public void Describe_ShouldKeepOnlyTheHost_WhenTheUrlIsHidden()
        => HttpRequestSenderJob.Describe(new HttpJobData { HideUrl = true }, "https://api.example.com/secret-path/abc").Should().Be("https://api.example.com");

    [Fact]
    public void Describe_ShouldNotEchoAnInvalidUrl()
        => HttpRequestSenderJob.Describe(new HttpJobData(), "not a url with a secret").Should().Be("(invalid url)");
}
