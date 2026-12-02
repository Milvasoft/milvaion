using FluentAssertions;
using Microsoft.Extensions.Options;
using Milvaion.Application.Dtos.AlertingDtos;
using Milvaion.Application.Dtos.NotificationChannelDtos;
using Milvaion.Application.Features.NotificationChannels;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Utils.Constants;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Domain.JsonModels;
using Milvaion.Infrastructure.Services.Alerting;
using Milvaion.Infrastructure.Services.Notifications;
using Milvaion.Infrastructure.Services.Secrets;
using Milvasoft.Core.Abstractions;
using Moq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Milvaion.UnitTests.InfrastructureTests.Alerting;

[Trait("Infrastructure Unit Tests", "Panel notification channels.")]
public class NotificationChannelTests
{
    private const string _botToken = "123456:not-a-real-telegram-bot-token";

    private static readonly NotificationMessage _message = new()
    {
        Title = "Title <b>",
        Body = "Body",
        Severity = AlertSeverity.Warning,
        Category = "Approval",
        Link = "https://milvaion.example.com/approvals",
        Actions = [new NotificationAction("Approve", "https://milvaion.example.com/approvals/link#t"), new NotificationAction("Bad", "javascript:alert(1)")]
    };

    private sealed class RecordingHandler(HttpStatusCode status = HttpStatusCode.OK, string answer = "internal-answer") : HttpMessageHandler
    {
        public HttpRequestMessage Request { get; private set; }
        public byte[] Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            Body = await request.Content.ReadAsByteArrayAsync(cancellationToken);

            return new HttpResponseMessage(status) { Content = new StringContent(answer) };
        }
    }

    private static INotificationChannel Create(NotificationChannelType type, NotificationChannelSettings settings, RecordingHandler handler)
    {
        var httpClientFactory = new Mock<IHttpClientFactory>();
        httpClientFactory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler, disposeHandler: false));

        return new NotificationChannelFactory(httpClientFactory.Object, new Lazy<IMilvaLogger>(() => Mock.Of<IMilvaLogger>()), Options.Create(new AlertingOptions())).Create(type, "ops", settings, projectId: null);
    }

    [Theory]
    [InlineData(NotificationChannelType.Slack)]
    [InlineData(NotificationChannelType.Teams)]
    [InlineData(NotificationChannelType.GoogleChat)]
    [InlineData(NotificationChannelType.Crewhall)]
    [InlineData(NotificationChannelType.Webhook)]
    public async Task Send_ThroughWebhookTypes_ShouldPostTheMessageWithItsLinks(NotificationChannelType type)
    {
        var handler = new RecordingHandler();

        var result = await Create(type, new NotificationChannelSettings { WebhookUrl = "https://hooks.example.com/x?key=k" }, handler).SendAsync(_message);

        result.Success.Should().BeTrue();
        handler.Request.RequestUri.Host.Should().Be("hooks.example.com");

        var body = Encoding.UTF8.GetString(handler.Body);
        body.Should().Contain("Approval").And.Contain("/approvals/link#t");

        if (type != NotificationChannelType.Webhook)
            body.Should().NotContain("javascript:");
    }

    [Fact]
    public async Task Send_ThroughTelegram_ShouldEscapeTheTextAndPostToTheBot()
    {
        var handler = new RecordingHandler();

        var result = await Create(NotificationChannelType.Telegram, new NotificationChannelSettings { BotToken = _botToken, ChatId = "-100123" }, handler).SendAsync(_message);

        result.Success.Should().BeTrue();
        handler.Request.RequestUri.ToString().Should().Be($"https://api.telegram.org/bot{_botToken}/sendMessage");

        var body = JsonDocument.Parse(handler.Body).RootElement;
        body.GetProperty("chat_id").GetString().Should().Be("-100123");
        body.GetProperty("text").GetString().Should().Contain("Title &lt;b&gt;");
        body.GetProperty("reply_markup").GetProperty("inline_keyboard").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task Send_ThroughWebhook_ShouldSignTheBody()
    {
        var handler = new RecordingHandler();

        await Create(NotificationChannelType.Webhook, new NotificationChannelSettings { WebhookUrl = "https://hooks.example.com/x", SigningSecret = "not-a-real-secret" }, handler).SendAsync(_message);

        var timestamp = handler.Request.Headers.GetValues(WebhookNotificationChannel.TimestampHeader).Single();
        byte[] signed = [.. Encoding.UTF8.GetBytes(timestamp + "."), .. handler.Body];
        var expected = Convert.ToHexStringLower(HMACSHA256.HashData("not-a-real-secret"u8.ToArray(), signed));

        handler.Request.Headers.GetValues(WebhookNotificationChannel.SignatureHeader).Single().Should().Be(expected);
    }

    [Fact]
    public async Task Send_WhenTheServerRefuses_ShouldFailWithoutItsAnswer()
    {
        var handler = new RecordingHandler(HttpStatusCode.Forbidden);

        var result = await Create(NotificationChannelType.Webhook, new NotificationChannelSettings { WebhookUrl = "https://hooks.example.com/x" }, handler).SendAsync(_message);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("403").And.NotContain("internal-answer");
    }

    [Theory]
    [InlineData("169.254.169.254", true)]
    [InlineData("::ffff:169.254.169.254", true)]
    [InlineData("64:ff9b::a9fe:a9fe", true)]
    [InlineData("2002:a9fe:a9fe::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("fd00:ec2::254", true)]
    [InlineData("0.0.0.0", true)]
    [InlineData("::", true)]
    [InlineData("224.0.0.1", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("172.31.255.255", false)]
    [InlineData("192.168.1.20", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("fd12::1", false)]
    public void Guard_ShouldBlockInternalAddresses(string address, bool alsoForGlobalChannels)
    {
        OutboundAddressGuard.IsBlocked(IPAddress.Parse(address), allowPrivate: false).Should().BeTrue();
        OutboundAddressGuard.IsBlocked(IPAddress.Parse(address), allowPrivate: true).Should().Be(alsoForGlobalChannels);
    }

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("100.128.0.1")]
    [InlineData("2606:4700::1111")]
    public void Guard_ShouldAllowPublicAddresses(string address) => OutboundAddressGuard.IsBlocked(IPAddress.Parse(address), allowPrivate: false).Should().BeFalse();

    [Theory]
    [InlineData(NotificationChannelType.Slack)]
    [InlineData(NotificationChannelType.GoogleChat)]
    [InlineData(NotificationChannelType.Webhook)]
    [InlineData(NotificationChannelType.Notifike)]
    public async Task ProjectChannel_ShouldUseTheGuardedClient(NotificationChannelType type)
    {
        var names = new List<string>();
        var httpClientFactory = new Mock<IHttpClientFactory>();
        httpClientFactory.Setup(f => f.CreateClient(It.IsAny<string>())).Callback<string>(names.Add).Returns(() => new HttpClient(new RecordingHandler()));

        var channel = new NotificationChannelFactory(httpClientFactory.Object, new Lazy<IMilvaLogger>(() => Mock.Of<IMilvaLogger>()), Options.Create(new AlertingOptions()))
            .Create(type, "ops", new NotificationChannelSettings { WebhookUrl = "https://hooks.example.com", BaseUrl = "https://n.example.com", ApiKey = "k", Recipients = ["a@example.com"] }, projectId: 7);

        await channel.SendAsync(_message);

        names.Should().NotBeEmpty().And.OnlyContain(n => n.EndsWith(ProjectHttpClientFactory.Suffix));
    }

    [Fact]
    public async Task ProjectMailChannel_ShouldNotContactAnInternalServer()
    {
        var channel = new NotificationChannelFactory(Mock.Of<IHttpClientFactory>(), new Lazy<IMilvaLogger>(() => Mock.Of<IMilvaLogger>()), Options.Create(new AlertingOptions()))
            .Create(NotificationChannelType.Email, "ops", new NotificationChannelSettings { SmtpHost = "127.0.0.1", From = "a@example.com", Recipients = ["b@example.com"] }, projectId: 7);

        (await channel.SendAsync(_message)).Message.Should().Contain("may not be contacted");
    }

    [Theory]
    [InlineData(NotificationChannelType.Slack, "http://hooks.example.com/x", false)]
    [InlineData(NotificationChannelType.Slack, "https://hooks.example.com/x", true)]
    [InlineData(NotificationChannelType.Webhook, "http://hooks.example.com/x", true)]
    [InlineData(NotificationChannelType.Webhook, "file:///etc/passwd", false)]
    [InlineData(NotificationChannelType.Webhook, "https://user:pass@hooks.example.com", false)]
    [InlineData(NotificationChannelType.Webhook, null, false)]
    public void Validate_ShouldAcceptOnlyWebAddresses(NotificationChannelType type, string url, bool valid)
        => (NotificationChannelRules.Validate(type, new NotificationChannelSettings { WebhookUrl = url }) is null).Should().Be(valid);

    [Theory]
    [InlineData(_botToken, "42", true)]
    [InlineData(_botToken, "@channel", true)]
    [InlineData("123456:short/../x", "42", false)]
    [InlineData(_botToken, "42&x=1", false)]
    public void Validate_ShouldCheckTelegramSettings(string token, string chatId, bool valid)
        => (NotificationChannelRules.Validate(NotificationChannelType.Telegram, new NotificationChannelSettings { BotToken = token, ChatId = chatId }) is null).Should().Be(valid);

    [Theory]
    [InlineData("smtp.example.com", "a@example.com", "b@example.com", true)]
    [InlineData("smtp.example.com", "a@example.com", "not an address", false)]
    [InlineData("smtp.example.com", "a@example.com\r\nBcc: x@example.com", "b@example.com", false)]
    [InlineData("smtp.example.com/path", "a@example.com", "b@example.com", false)]
    public void Validate_ShouldCheckEmailSettings(string host, string from, string recipient, bool valid)
        => (NotificationChannelRules.Validate(NotificationChannelType.Email, new NotificationChannelSettings { SmtpHost = host, From = from, Recipients = [recipient] }) is null).Should().Be(valid);

    [Theory]
    [InlineData("Slack", false)]
    [InlineData("internalnotification", false)]
    [InlineData("Team chat", true)]
    [InlineData("", false)]
    public void ValidateName_ShouldRefuseConfigurationChannelNames(string name, bool valid) => (NotificationChannelRules.ValidateName(name) is null).Should().Be(valid);

    [Fact]
    public void Merge_ShouldKeepBlankSecretsOnlyForTheSameServer()
    {
        var stored = new NotificationChannelSettings { SmtpHost = "smtp.example.com", SmtpPassword = "stored" };

        var same = NotificationChannelRules.Merge(NotificationChannelType.Email, new NotificationChannelSettings { SmtpHost = "smtp.example.com" }, stored);
        var moved = NotificationChannelRules.Merge(NotificationChannelType.Email, new NotificationChannelSettings { SmtpHost = "other.example.com" }, stored);

        same.SmtpPassword.Should().Be("stored");
        moved.SmtpPassword.Should().BeNull();
        NotificationChannelRules.LosesPassword(moved, stored).Should().BeTrue();

        NotificationChannelRules.Merge(NotificationChannelType.Notifike,
                                       new NotificationChannelSettings { BaseUrl = "https://other.example.com" },
                                       new NotificationChannelSettings { BaseUrl = "https://notifike.example.com", ApiKey = "stored" }).ApiKey.Should().BeNull();
    }

    [Fact]
    public void Dto_ShouldNeverCarrySecrets()
    {
        var dto = NotificationChannelDto.From(new ResolvedNotificationChannel
        {
            Name = "ops",
            Settings = new NotificationChannelSettings { WebhookUrl = "not-a-real-1", SigningSecret = "not-a-real-2", BotToken = "not-a-real-3", SmtpPassword = "not-a-real-4", ApiKey = "not-a-real-5" }
        });

        JsonSerializer.Serialize(dto).Should().NotContain("not-a-real");
        dto.StoredSecrets.Should().HaveCount(5);
    }

    [Fact]
    public void Settings_ShouldRoundTripEncryptedAndStayBoundToTheRow()
    {
        var options = new SecretsOptions { Database = new DatabaseSecretsOptions { EncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) } };
        var cipher = new AesGcmSecretCipher(Mock.Of<IOptionsMonitor<SecretsOptions>>(m => m.CurrentValue == options));
        var channel = new NotificationChannel { Id = Guid.NewGuid(), Type = NotificationChannelType.Telegram };

        NotificationChannelRules.Encrypt(cipher, channel, new NotificationChannelSettings { BotToken = _botToken });

        channel.EncryptedSettings.Should().NotContain(_botToken);
        NotificationChannelRules.Decrypt(cipher, channel).BotToken.Should().Be(_botToken);

        channel.Id = Guid.NewGuid();
        var moved = () => NotificationChannelRules.Decrypt(cipher, channel);
        moved.Should().Throw<InvalidOperationException>();
    }

    [Theory]
    [InlineData(null, 7, true)]
    [InlineData(null, null, true)]
    [InlineData(7, 7, true)]
    [InlineData(7, 8, false)]
    [InlineData(7, null, false)]
    public void Carries_ShouldRespectTheProject(int? channelProject, int? messageProject, bool expected)
        => new ResolvedNotificationChannel { Enabled = true, ProjectId = channelProject, Channel = Mock.Of<INotificationChannel>() }.Carries(messageProject).Should().Be(expected);

    [Fact]
    public async Task AlertNotifier_ShouldUsePanelChannelsAndAlwaysThePanel()
    {
        var panelChannel = new Mock<INotificationChannel>();
        panelChannel.Setup(c => c.Name).Returns("ops");
        panelChannel.Setup(c => c.SendAsync(It.IsAny<NotificationMessage>(), It.IsAny<CancellationToken>())).ReturnsAsync(ChannelResult.Successful("ops"));

        var registry = new Mock<INotificationChannelRegistry>();
        registry.Setup(r => r.GetForAlertAsync(It.Is<IReadOnlyCollection<string>>(n => n.Contains("ops") && n.Contains("missing")), null, It.IsAny<CancellationToken>())).ReturnsAsync([panelChannel.Object]);

        var panel = new Mock<IAlertChannel>();
        panel.Setup(c => c.ChannelName).Returns(nameof(AlertChannelType.InternalNotification));
        panel.Setup(c => c.SendAsync(It.IsAny<AlertType>(), It.IsAny<AlertPayload>(), It.IsAny<CancellationToken>())).ReturnsAsync(ChannelResult.Successful("InternalNotification"));

        var settings = new Mock<ISettingsProvider>();
        settings.Setup(s => s.Current).Returns(new AppSettingsDocument());

        var options = new AlertingOptions { Alerts = new() { [AlertType.JobAutoDisabled] = new AlertConfig { Routes = ["ops", "missing"] } } };
        var notifier = new AlertNotifier(Options.Create(options),
                                         [panel.Object],
                                         new Lazy<IMilvaLogger>(() => Mock.Of<IMilvaLogger>()),
                                         settings.Object,
                                         registry.Object);

        var result = await notifier.SendAsync(AlertType.JobAutoDisabled, new AlertPayload { Title = "T", Message = "M" });

        result.ChannelResults.Should().HaveCount(3);
        panelChannel.Verify(c => c.SendAsync(It.Is<NotificationMessage>(m => m.Title == "T" && m.Category == "JobAutoDisabled"), It.IsAny<CancellationToken>()), Times.Once);
        panel.Verify(c => c.SendAsync(AlertType.JobAutoDisabled, It.IsAny<AlertPayload>(), It.IsAny<CancellationToken>()), Times.Once);
    }
}
