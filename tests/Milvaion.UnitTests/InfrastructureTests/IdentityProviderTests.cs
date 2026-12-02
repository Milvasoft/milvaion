using FluentAssertions;
using Milvaion.Application.Dtos.IdentityProviderDtos;
using Milvaion.Application.Features.IdentityProviders;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Utils.Constants;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Domain.JsonModels;
using Milvaion.Infrastructure.Services.Secrets;
using Moq;
using System.Security.Cryptography;
using System.Text.Json;

namespace Milvaion.UnitTests.InfrastructureTests;

[Trait("Infrastructure Unit Tests", "Identity providers: precedence, routing, validation and encryption.")]
public class IdentityProviderTests
{
    private static ResolvedIdentityProvider Oidc(string name, string authority, bool enabled = true, string validIssuers = null) => new()
    {
        Id = Guid.NewGuid(),
        Type = ExternalProvider.Oidc,
        Name = name,
        Enabled = enabled,
        Oidc = new OidcOptions { Enabled = enabled, Authority = authority, ValidIssuers = validIssuers, ClientId = "spa" }
    };

    private static ResolvedIdentityProvider Ldap(string name, bool enabled = true) => new()
    {
        Id = Guid.NewGuid(),
        Type = ExternalProvider.Ldap,
        Name = name,
        Enabled = enabled,
        Ldap = new LdapOptions { Enabled = enabled, Host = "ldap.example.com" }
    };

    private static AuthenticationOptions Config(bool oidc = false, bool ldap = false) => new()
    {
        Oidc = new OidcOptions { Enabled = oidc, Authority = oidc ? "https://config.example.com" : null },
        Ldap = new LdapOptions { Enabled = ldap, Host = ldap ? "config.example.com" : null }
    };

    [Fact]
    public void Build_WithSameName_ShouldLetTheDatabaseProviderWin()
    {
        var snapshot = IdentityProviderSnapshot.Build(Config(oidc: true), [Oidc("oidc", "https://db.example.com")]);

        snapshot.FindOidcByIssuer("https://db.example.com").Should().NotBeNull();
        snapshot.FindOidcByIssuer("https://config.example.com").Should().BeNull();
        snapshot.Providers.Single(p => p.IsFromConfiguration).Overridden.Should().BeTrue();
    }

    [Fact]
    public void Build_WithDisabledDatabaseProviderOfTheSameName_ShouldNotFallBackToConfiguration()
        => IdentityProviderSnapshot.Build(Config(oidc: true), [Oidc("Oidc", "https://db.example.com", enabled: false)]).UsableOidc.Should().BeEmpty();

    [Fact]
    public void Build_WithDifferentNames_ShouldKeepBoth()
    {
        var snapshot = IdentityProviderSnapshot.Build(Config(oidc: true, ldap: true), [Oidc("Keycloak", "https://db.example.com")]);

        snapshot.UsableOidc.Select(p => p.Name).Should().Equal("Keycloak", "Oidc");
        snapshot.UsableLdap.Name.Should().Be("Ldap");
    }

    [Fact]
    public void Build_WithoutConfiguredProviders_ShouldListNone()
        => IdentityProviderSnapshot.Build(Config(), []).Providers.Should().BeEmpty();

    [Theory]
    [InlineData("https://other.example.com")]
    [InlineData("https://a.example.com/")]
    [InlineData("")]
    [InlineData(null)]
    public void FindOidcByIssuer_WithAnotherIssuer_ShouldFindNothing(string issuer)
        => IdentityProviderSnapshot.Build(null, [Oidc("A", "https://a.example.com")]).FindOidcByIssuer(issuer).Should().BeNull();

    [Fact]
    public void FindOidcByIssuer_WithUnusableProvider_ShouldFindNothing()
    {
        var unreadable = new ResolvedIdentityProvider { Id = Guid.NewGuid(), Type = ExternalProvider.Oidc, Name = "Broken", Enabled = true, SettingsUnreadable = true };

        var snapshot = IdentityProviderSnapshot.Build(null, [unreadable, Oidc("Off", "https://off.example.com", enabled: false)]);

        snapshot.FindOidcByIssuer("https://off.example.com").Should().BeNull();
        snapshot.UsableOidc.Should().BeEmpty();
    }

    [Fact]
    public void FindConflict_WithIssuerOfAnotherProvider_ShouldRefuse()
    {
        var current = IdentityProviderSnapshot.Build(Config(oidc: true), [Oidc("A", "https://a.example.com")]);

        IdentityProviderRules.FindConflict(Oidc("B", "https://b.example.com", validIssuers: "https://a.example.com"), current, null).Should().Be(MessageKey.IdentityProviderIssuerInUse);
        IdentityProviderRules.FindConflict(Oidc("B", "https://config.example.com"), current, null).Should().Be(MessageKey.IdentityProviderIssuerInUse);
        IdentityProviderRules.FindConflict(Oidc("Oidc", "https://config.example.com"), current, null).Should().BeNull();
        IdentityProviderRules.FindConflict(Oidc("B", "https://a.example.com", enabled: false), current, null).Should().BeNull();
    }

    [Fact]
    public void FindConflict_WhenARenameReactivatesTheConfigurationProvider_ShouldRefuse()
    {
        var existing = Oidc("Oidc", "https://config.example.com");
        var current = IdentityProviderSnapshot.Build(Config(oidc: true), [existing]);

        var renamed = new ResolvedIdentityProvider { Id = existing.Id, Type = existing.Type, Name = "Renamed", Enabled = true, Oidc = existing.Oidc };

        IdentityProviderRules.FindConflict(renamed, current, null).Should().Be(MessageKey.IdentityProviderIssuerInUse);
    }

    [Fact]
    public void FindConflict_WithMilvaionsOwnIssuer_ShouldRefuse()
        => IdentityProviderRules.FindConflict(Oidc("A", "https://a.example.com", validIssuers: "https://milvaion.example.com"),
                                              IdentityProviderSnapshot.Build(null, []),
                                              "https://milvaion.example.com").Should().Be(MessageKey.IdentityProviderIssuerIsLocal);

    [Fact]
    public void FindConflict_WithSecondLdap_ShouldRefuse()
        => IdentityProviderRules.FindConflict(Ldap("B"), IdentityProviderSnapshot.Build(null, [Ldap("A")]), null).Should().Be(MessageKey.IdentityProviderLdapAlreadyEnabled);

    [Theory]
    [InlineData("http://idp.example.com", true, false)]
    [InlineData("http://idp.example.com", false, true)]
    [InlineData("https://idp.example.com", true, true)]
    [InlineData("https://user:pass@idp.example.com", true, false)]
    [InlineData("file:///etc/passwd", false, false)]
    [InlineData("idp.example.com", true, false)]
    [InlineData(null, true, false)]
    public void ValidateOidc_ShouldAcceptOnlyWebAddresses(string authority, bool requireHttps, bool valid)
        => (IdentityProviderRules.ValidateOidc(new OidcProviderSettingsDto { Authority = authority, RequireHttpsMetadata = requireHttps, ClientId = "spa", Audience = "spa" }) is null).Should().Be(valid);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidateOidc_WithoutAudience_ShouldRefuse(string audience)
        => IdentityProviderRules.ValidateOidc(new OidcProviderSettingsDto { Authority = "https://idp.example.com", ClientId = "spa", Audience = audience })
                                .Should().Be(MessageKey.IdentityProviderAudienceRequired);

    [Theory]
    [InlineData("https://a.example.com, http://b.example.com", true)]
    [InlineData("ldap.example.com", false)]
    [InlineData("https://a.example.com, ldap.example.com", false)]
    public void ValidateOidc_ShouldAcceptOnlyWebAddressesAsIssuers(string validIssuers, bool valid)
        => (IdentityProviderRules.ValidateOidc(new OidcProviderSettingsDto { Authority = "https://idp.example.com", ClientId = "spa", Audience = "spa", ValidIssuers = validIssuers }) is null).Should().Be(valid);

    [Fact]
    public void Build_WithConfiguredProviderWithoutAudience_ShouldStillUseIt()
        => IdentityProviderSnapshot.Build(Config(oidc: true), []).UsableOidc.Should().ContainSingle();

    [Theory]
    [InlineData("ldap.example.com", 636, null, true)]
    [InlineData("ldap://ldap.example.com", 636, null, false)]
    [InlineData("a.example.com b.example.com", 636, null, false)]
    [InlineData("ldap.example.com", 0, null, false)]
    [InlineData("ldap.example.com", 636, "uid=fixed", false)]
    [InlineData("ldap.example.com", 636, "uid={0},{1}", false)]
    [InlineData("ldap.example.com", 636, "uid={0},ou=users", true)]
    public void ValidateLdap_ShouldCheckHostPortAndTemplates(string host, int port, string userDnFormat, bool valid)
        => (IdentityProviderRules.ValidateLdap(new LdapProviderSettingsDto { Host = host, Port = port, UserDnFormat = userDnFormat }) is null).Should().Be(valid);

    [Fact]
    public void ValidateRoleMappings_WithDuplicateOrIncompleteMapping_ShouldRefuse()
    {
        IdentityProviderRules.ValidateRoleMappings([new() { ProviderRole = "ops", LocalRoles = ["A"] }, new() { ProviderRole = "OPS", LocalRoles = ["B"] }]).Should().NotBeNull();
        IdentityProviderRules.ValidateRoleMappings([new() { ProviderRole = "ops", LocalRoles = [] }]).Should().NotBeNull();
        IdentityProviderRules.ValidateRoleMappings([new() { ProviderRole = "ops", LocalRoles = ["A,B"] }]).Should().NotBeNull();
        IdentityProviderRules.ValidateRoleMappings([new() { ProviderRole = "ops", LocalRoles = ["A"] }]).Should().BeNull();
    }

    [Fact]
    public void RoleMappings_ShouldGrantMappedLocalRolesAndNothingForTheRest()
    {
        var options = new LdapOptions { RoleMappings = RoleMappingResolver.ToDictionary([new() { ProviderRole = "Admins", LocalRoles = ["Operators", "Viewers"] }]) };

        var (mirrored, local) = options.ResolveRoles(["admins", "Staff"]);

        mirrored.Should().Equal("Staff");
        local.Should().Equal("Operators", "Viewers");
    }

    [Fact]
    public void Settings_ShouldRoundTripEncryptedAndStayBoundToTheRow()
    {
        var options = new SecretsOptions { Database = new DatabaseSecretsOptions { EncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) } };
        var cipher = new AesGcmSecretCipher(Mock.Of<Microsoft.Extensions.Options.IOptionsMonitor<SecretsOptions>>(m => m.CurrentValue == options));

        var provider = new IdentityProvider { Id = Guid.NewGuid(), Type = ExternalProvider.Ldap, Name = "AD" };

        IdentityProviderSettings.Encrypt(cipher, provider, new LdapOptions { Host = "ldap.example.com", BindPassword = "not-a-real-password" });

        provider.EncryptedSettings.Should().NotContain("not-a-real-password").And.NotContain("ldap.example.com");
        IdentityProviderSettings.Decrypt<LdapOptions>(cipher, provider).BindPassword.Should().Be("not-a-real-password");

        provider.Id = Guid.NewGuid();

        var moved = () => IdentityProviderSettings.Decrypt<LdapOptions>(cipher, provider);
        moved.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Dto_ShouldNeverCarrySecrets()
    {
        var oidc = new ResolvedIdentityProvider { Type = ExternalProvider.Oidc, Name = "A", Oidc = new OidcOptions { ClientSecret = "not-a-real-secret" } };
        var ldap = new ResolvedIdentityProvider { Type = ExternalProvider.Ldap, Name = "B", Ldap = new LdapOptions { BindPassword = "not-a-real-password" } };

        var json = JsonSerializer.Serialize(new[] { IdentityProviderDto.From(oidc), IdentityProviderDto.From(ldap) });

        json.Should().NotContain("not-a-real").And.Contain("\"HasClientSecret\":true").And.Contain("\"HasBindPassword\":true");
    }

    [Fact]
    public void ToOptions_WithoutServiceAccount_ShouldDropTheStoredPassword()
        => new LdapProviderSettingsDto { Host = "ldap.example.com", BindDn = "" }.ToOptions("stored").BindPassword.Should().BeNull();

    [Fact]
    public void ToOptions_WithBlankSecret_ShouldKeepTheStoredOne()
        => new OidcProviderSettingsDto { ClientSecret = "" }.ToOptions("stored").ClientSecret.Should().Be("stored");
}
