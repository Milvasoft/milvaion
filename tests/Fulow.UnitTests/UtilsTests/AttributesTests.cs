using FluentAssertions;
using Fulow.Application.Utils.Attributes;
using Fulow.Application.Utils.PermissionManager;
using Fulow.Domain.Enums;

namespace Fulow.UnitTests.UtilsTests;

[Trait("Utils Unit Tests", "Attributes unit tests.")]
public class AttributesTests
{
    [Fact]
    public void AuthAttribute_DefaultConstructor_ShouldSetSuperAdminRole()
    {
        // Act
        var attribute = new AuthAttribute();

        // Assert
        attribute.Roles.Should().BeNull();
    }

    [Fact]
    public void AuthAttribute_ConstructorWithRoles_ShouldSetRolesCorrectly()
    {
        // Arrange
        var roles = new[] { "Role1", "Role2" };
        var expectedRoles = $"{PermissionCatalog.App.SuperAdmin},Role1,Role2";

        // Act
        var attribute = new AuthAttribute(roles);

        // Assert
        attribute.Roles.Should().Be(expectedRoles);
    }

    [Fact]
    public void AuthAttribute_ConstructorWithEmptyRoles_ShouldSetSuperAdminRole()
    {
        // Arrange
        var roles = Array.Empty<string>();
        var expectedRoles = PermissionCatalog.App.SuperAdmin + ",";

        // Act
        var attribute = new AuthAttribute(roles);

        // Assert
        attribute.Roles.Should().Be(expectedRoles);
    }

    [Fact]
    public void Activity_PropertyGetterSetter_ShouldWorkCorrectly()
    {
        // Arrange
        var activity = UserActivity.CreateUser;

        // Act
        var attribute = new UserActivityTrackAttribute(activity);

        // Assert
        attribute.Activity.Should().Be(activity);
    }
}
