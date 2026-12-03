using EmailWorker.Jobs;
using EmailWorker.Options;
using EmailWorker.Services;
using FluentAssertions;

namespace Milvaion.UnitTests.WorkerTests;

/// <summary>
/// MLV-WRK-05: job data cannot send from any address, to any number of recipients, or set sender headers.
/// </summary>
[Trait("Worker Unit Tests", "EmailWorker send policy.")]
public class EmailSendPolicyTests
{
    private static SmtpConfig Config(Action<SmtpConfig> configure = null)
    {
        var config = new SmtpConfig { DefaultFromEmail = "noreply@example.com" };

        configure?.Invoke(config);

        return config;
    }

    private static EmailJobData Mail(Action<EmailJobData> configure = null)
    {
        var mail = new EmailJobData { To = ["user@example.com"], Subject = "s", Body = "b" };

        configure?.Invoke(mail);

        return mail;
    }

    [Fact]
    public void OrdinaryMail_ShouldBeAllowed()
        => EmailSendPolicy.FindViolation(Mail(), Config()).Should().BeNull();

    [Theory]
    [InlineData("noreply@example.com")]
    [InlineData("NoReply@Example.com")]
    public void TheDefaultSender_ShouldBeAllowed(string from)
        => EmailSendPolicy.FindViolation(Mail(m => m.FromEmail = from), Config()).Should().BeNull();

    [Fact]
    public void AnotherSender_ShouldBeRefusedByDefault()
        => EmailSendPolicy.FindViolation(Mail(m => m.FromEmail = "ceo@example.com"), Config()).Should().NotBeNull();

    [Fact]
    public void AnotherSender_ShouldBeAllowed_WhenListedOrOverrideIsOn()
    {
        EmailSendPolicy.FindViolation(Mail(m => m.FromEmail = "billing@example.com"), Config(c => c.AllowedFromAddresses = ["billing@example.com"])).Should().BeNull();
        EmailSendPolicy.FindViolation(Mail(m => m.FromEmail = "anyone@example.com"), Config(c => c.AllowFromOverride = true)).Should().BeNull();
    }

    [Fact]
    public void TooManyRecipients_ShouldBeRefused()
    {
        var mail = Mail(m => m.Bcc = [.. Enumerable.Range(0, 100).Select(i => $"u{i}@example.com")]);

        EmailSendPolicy.FindViolation(mail, Config()).Should().NotBeNull();
        EmailSendPolicy.FindViolation(mail, Config(c => c.MaxRecipients = 0)).Should().BeNull();
    }

    [Theory]
    [InlineData("user@other.com", false)]
    [InlineData("user@example.com", true)]
    [InlineData("user@mail.example.com", true)]
    [InlineData("user@evilexample.com", false)]
    public void RecipientDomains_ShouldBeLimited_WhenConfigured(string to, bool allowed)
    {
        var violation = EmailSendPolicy.FindViolation(Mail(m => m.To = [to]), Config(c => c.AllowedRecipientDomains = ["example.com", "*.example.com"]));

        (violation == null).Should().Be(allowed);
    }

    [Theory]
    [InlineData("From")]
    [InlineData("sender")]
    [InlineData("Return-Path")]
    [InlineData("DKIM-Signature")]
    [InlineData("ARC-Seal")]
    [InlineData("Bcc")]
    public void SenderAndRoutingHeaders_ShouldBeRefused(string header)
        => EmailSendPolicy.FindViolation(Mail(m => m.CustomHeaders = new() { [header] = "x" }), Config()).Should().NotBeNull();

    [Fact]
    public void OtherCustomHeaders_ShouldBeAllowed()
        => EmailSendPolicy.FindViolation(Mail(m => m.CustomHeaders = new() { ["X-Campaign"] = "x", ["List-Unsubscribe"] = "<mailto:u@example.com>" }), Config()).Should().BeNull();
}
