using FluentAssertions;
using Milvaion.Application.Dtos.NotificationChannelDtos;
using Milvaion.Application.Features.NotificationChannels;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Domain.Enums;
using Moq;
using System.Text.Json;

namespace Milvaion.UnitTests.ApplicationTests;

/// <summary>
/// The configuration channels shown read-only in the panel: what they say, which alerts use them, and no secrets.
/// </summary>
[Trait("Application Unit Tests", "Configuration channels are listed without secrets.")]
public class ConfiguredNotificationChannelsTests
{
    private const string _webhook = "https://chat.example.com/hook?key=top-secret-key";
    private const string _password = "top-secret-password";

    [Fact]
    public void Describe_ShouldListEveryConfigurationChannelWithItsSettings()
    {
        var channels = ConfiguredNotificationChannels.Describe(Options(), Notifier());

        channels.Select(c => c.Name).Should().Equal("Email", "Slack", "Teams", "GoogleChat", "Crewhall", "InternalNotification");

        var crewhall = channels.Single(c => c.Name == "Crewhall");
        crewhall.Enabled.Should().BeTrue();
        crewhall.SendOnlyInProduction.Should().BeFalse();
        crewhall.DefaultTarget.Should().Be("ops");

        // Without its own setting a channel follows the global one.
        var googleChat = channels.Single(c => c.Name == "GoogleChat");
        googleChat.SendOnlyInProduction.Should().BeTrue();
        googleChat.DefaultTarget.Should().Be("monitoring");

        channels.Single(c => c.Name == "Slack").Enabled.Should().BeFalse();
        channels.Single(c => c.Name == "Email").DefaultTarget.Should().Be("Milvaion Alerts");
    }

    [Fact]
    public void Describe_ShouldListTheEnabledAlertsThatRouteToAChannel()
    {
        var channels = ConfiguredNotificationChannels.Describe(Options(), Notifier());

        channels.Single(c => c.Name == "Crewhall").UsedByAlerts.Should().Equal(nameof(AlertType.JobAutoDisabled));

        // Enabled, but no rule names it.
        channels.Single(c => c.Name == "GoogleChat").UsedByAlerts.Should().BeEmpty();

        // A disabled alert does not count.
        channels.Single(c => c.Name == "Email").UsedByAlerts.Should().BeEmpty();

        var dashboard = channels.Single(c => c.Name == "InternalNotification");
        dashboard.AlwaysOn.Should().BeTrue();
        dashboard.UsedByAlerts.Should().Contain(nameof(AlertType.JobAutoDisabled)).And.NotContain(nameof(AlertType.ZombieOccurrenceDetected));
    }

    [Fact]
    public void Describe_WithoutANotifier_ShouldListNoUsers()
        => ConfiguredNotificationChannels.Describe(Options(), null).Should().OnlyContain(c => c.UsedByAlerts.Count == 0);

    [Fact]
    public void Describe_ShouldNeverCarryASecret()
    {
        var json = JsonSerializer.Serialize(new NotificationChannelListDto { ConfiguredChannels = ConfiguredNotificationChannels.Describe(Options(), Notifier()) });

        json.Should().NotContain("top-secret").And.NotContain("chat.example.com").And.NotContain("smtp.example.com").And.NotContain("sender@example.com");

        typeof(ConfiguredNotificationChannelDto).GetProperties().Select(p => p.Name)
                                                .Should().BeEquivalentTo("Name", "Enabled", "SendOnlyInProduction", "DefaultTarget", "AlwaysOn", "UsedByAlerts");
    }

    private static AlertingOptions Options() => new()
    {
        SendOnlyInProduction = true,
        Channels = new AlertChannelsOptions
        {
            Email = new EmailChannelOptions
            {
                Enabled = true,
                DisplayName = "Milvaion Alerts",
                From = "alerts@example.com",
                SenderEmail = "sender@example.com",
                SenderPassword = _password,
                SmtpHost = "smtp.example.com"
            },
            Slack = new SlackChannelOptions { Enabled = false, Channels = [new SlackChannelConfig { Channel = "alerts", WebhookUrl = _webhook }] },
            GoogleChat = new GoogleChatChannelOptions { Enabled = true, DefaultSpace = "monitoring", Spaces = [new GoogleChatSpaceConfig { Space = "monitoring", WebhookUrl = _webhook }] },
            Crewhall = new CrewhallChannelOptions { Enabled = true, SendOnlyInProduction = false, DefaultChat = "ops", Chats = [new CrewhallChatConfig { Chat = "ops", WebhookUrl = _webhook }] }
        }
    };

    /// <summary>
    /// JobAutoDisabled goes to Crewhall, ZombieOccurrenceDetected (disabled) to Email, everything else to the dashboard.
    /// </summary>
    private static IAlertNotifier Notifier()
    {
        var notifier = new Mock<IAlertNotifier>();

        notifier.Setup(n => n.IsAlertEnabled(It.IsAny<AlertType>())).Returns<AlertType>(a => a != AlertType.ZombieOccurrenceDetected);
        notifier.Setup(n => n.GetRoutesForAlert(It.IsAny<AlertType>())).Returns<AlertType>(a => a switch
        {
            AlertType.JobAutoDisabled => ["crewhall", "InternalNotification"],
            AlertType.ZombieOccurrenceDetected => ["Email"],
            _ => ["InternalNotification"]
        });

        return notifier.Object;
    }
}
