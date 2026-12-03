using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using WireMock.RequestBuilders;
using WireMock.Server;
using WireResponse = WireMock.ResponseBuilders.Response;

namespace Milvaion.IntegrationTests.TestBase;

/// <summary>
/// Host that accepts the tokens of a fake OIDC provider, with projects enabled.
/// </summary>
public class OidcWebApplicationFactory : CustomWebApplicationFactory
{
    private const string _audience = "milvaion-spa";
    private const string _oidc = "MilvaionConfig__Authentication__Oidc__";
    private const string _projects = "MilvaionConfig__Projects__Enabled";

    private readonly WireMockServer _provider = WireMockServer.Start();
    private readonly RsaSecurityKey _key = new(RSA.Create(2048)) { KeyId = Guid.NewGuid().ToString("N") };

    protected override string DatabaseName => "testDb_oidc";

    public string Issuer => _provider.Url;

    public OidcWebApplicationFactory()
    {
        var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(new RsaSecurityKey(_key.Rsa.ExportParameters(false)) { KeyId = _key.KeyId });

        _provider.Given(Request.Create().WithPath("/.well-known/openid-configuration").UsingGet())
                 .RespondWith(WireResponse.Create().WithStatusCode(200).WithBodyAsJson(new { issuer = Issuer, authorization_endpoint = $"{Issuer}/a", token_endpoint = $"{Issuer}/t", jwks_uri = $"{Issuer}/keys" }));

        _provider.Given(Request.Create().WithPath("/keys").UsingGet())
                 .RespondWith(WireResponse.Create().WithStatusCode(200).WithBodyAsJson(new { keys = new[] { new { kty = "RSA", use = "sig", kid = jwk.Kid, n = jwk.N, e = jwk.E } } }));
    }

    protected override void ConfigureAdditionalEnvironmentVariables()
    {
        foreach (var (name, value) in Settings())
            Environment.SetEnvironmentVariable(name, value);
    }

    protected override void ClearAdditionalEnvironmentVariables()
    {
        foreach (var (name, _) in Settings())
            Environment.SetEnvironmentVariable(name, null);
    }

    private IEnumerable<(string Name, string Value)> Settings() =>
    [
        (_oidc + "Enabled", "true"),
        (_oidc + "Authority", Issuer),
        (_oidc + "Audience", _audience),
        (_oidc + "ClientId", _audience),
        (_oidc + "RequireHttpsMetadata", "false"),
        (_oidc + "RoleMappings__reader", "ReaderRole"),
        (_projects, "true"),
        ("MilvaionConfig__Projects__CacheSeconds", "1")
    ];

    public string CreateToken(params Claim[] claims)
        => new JwtSecurityTokenHandler { OutboundClaimTypeMap = new Dictionary<string, string>() }.WriteToken(new JwtSecurityToken(Issuer, _audience, claims, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(5), new SigningCredentials(_key, SecurityAlgorithms.RsaSha256)));

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();

        _provider.Stop();
        _provider.Dispose();
    }
}

[CollectionDefinition(nameof(OidcTestCollection))]
public class OidcTestCollection : ICollectionFixture<OidcWebApplicationFactory>;
