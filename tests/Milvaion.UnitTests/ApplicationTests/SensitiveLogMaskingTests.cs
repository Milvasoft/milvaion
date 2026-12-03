using FluentAssertions;
using Milvaion.Application.Dtos.ApiKeyDtos;
using Milvaion.Application.Features.Secrets;
using Milvaion.Application.Features.Users.CreateUser;
using Milvaion.Application.Features.Users.UpdateUser;
using Milvasoft.Interception.Interceptors.Logging;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Milvaion.UnitTests.ApplicationTests;

/// <summary>
/// MLV-APP-03: the [Log] interceptor writes the request and the response of a handler to the application log.
/// Passwords, tokens, secrets and keys in them must be masked.
/// </summary>
[Trait("Application Unit Tests", "Sensitive values are masked in logs.")]
public partial class SensitiveLogMaskingTests
{
    [Theory]
    [InlineData(typeof(CreateUserCommand), nameof(CreateUserCommand.Password))]
    [InlineData(typeof(UpdateUserCommand), nameof(UpdateUserCommand.NewPassword))]
    [InlineData(typeof(CreatedApiKeyDto), nameof(CreatedApiKeyDto.Key))]
    [InlineData(typeof(CreateSecretCommand), nameof(CreateSecretCommand.Value))]
    [InlineData(typeof(UpdateSecretCommand), nameof(UpdateSecretCommand.Value))]
    public void KnownSensitiveValues_ShouldBeMasked(Type type, string property)
        => type.GetProperty(property).GetCustomAttribute<LogMaskedAttribute>(inherit: true).Should().NotBeNull();

    [Fact]
    public void EveryPasswordTokenOrSecretOfARequestOrResponse_ShouldBeMasked()
    {
        var unmasked = typeof(CreateUserCommand).Assembly.GetTypes()
                                                 .Where(t => t.Namespace?.Contains(".Features.") == true || t.Namespace?.Contains(".Dtos") == true || t.Name is "NotificationChannelSettings" or "ConnectorDefinition")
                                                 .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Select(p => (Type: t, Property: p)))
                                                 .Where(x => SensitiveNameRegex().IsMatch(x.Property.Name) && x.Property.PropertyType != typeof(bool))
                                                 .Where(x => x.Property.GetCustomAttribute<LogMaskedAttribute>(inherit: true) == null)
                                                 .Select(x => $"{x.Type.FullName}.{x.Property.Name}")
                                                 .ToList();

        unmasked.Should().BeEmpty();
    }

    [GeneratedRegex("(Password|Secret|Token)$")]
    private static partial Regex SensitiveNameRegex();
}
