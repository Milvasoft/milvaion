using FluentAssertions;
using FluentValidation.TestHelper;
using Milvaion.Application.Features.ApiKeys.DeleteApiKey;
using Milvaion.Application.Features.ApiKeys.RevokeApiKey;
using Milvaion.Application.Features.ApiKeys.UpdateApiKey;
using Milvaion.Application.Features.Roles.DeleteRole;
using Milvaion.Application.Features.Users.DeleteUser;
using Milvaion.Application.Utils.Constants;
using Milvasoft.Core.Abstractions.Localization;
using Milvasoft.Types.Classes;
using Moq;

namespace Milvaion.UnitTests.ApplicationTests;

/// <summary>
/// Only entities that are really seeded (roles, users, languages, permissions) refuse ids below the seed range.
/// API keys have no seed data, so a key with a small id must stay editable.
/// </summary>
[Trait("Application Unit Tests", "Seed protection is limited to seeded entities.")]
public class SeedProtectionValidatorTests
{
    private readonly IMilvaLocalizer _localizer;

    public SeedProtectionValidatorTests()
    {
        var mock = new Mock<IMilvaLocalizer>();
        mock.Setup(l => l[It.IsAny<string>()]).Returns((string key) => new LocalizedValue(key, key));
        mock.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns((string key, object[] _) => new LocalizedValue(key, key));
        _localizer = mock.Object;
    }

    [Fact]
    public void ApiKeyCommands_WithSmallId_ShouldBeValid()
    {
        new UpdateApiKeyCommandValidator(_localizer).TestValidate(new UpdateApiKeyCommand { Id = 1 }).IsValid.Should().BeTrue();
        new DeleteApiKeyCommandValidator(_localizer).TestValidate(new DeleteApiKeyCommand { ApiKeyId = 1 }).IsValid.Should().BeTrue();
        new RevokeApiKeyCommandValidator(_localizer).TestValidate(new RevokeApiKeyCommand { ApiKeyId = 1 }).IsValid.Should().BeTrue();
    }

    [Fact]
    public void SeededEntities_WithSeedId_ShouldStillBeRefused()
    {
        new DeleteRoleCommandValidator(_localizer).TestValidate(new DeleteRoleCommand { RoleId = 1 })
            .ShouldHaveValidationErrorFor(c => c.RoleId).WithErrorMessage(MessageKey.DefaultValueCannotModify);

        new DeleteUserCommandValidator(_localizer).TestValidate(new DeleteUserCommand { UserId = 1 })
            .ShouldHaveValidationErrorFor(c => c.UserId).WithErrorMessage(MessageKey.DefaultValueCannotModify);
    }
}
