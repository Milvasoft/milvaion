using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Milvaion.Api.AppStartup;
using System.Text.Encodings.Web;

namespace Milvaion.Api.Services;

/// <summary>
/// Authenticates a bearer token that was not issued by Milvaion with the OIDC provider its issuer belongs to. The
/// provider is looked up on every request, so one that was added, changed or disabled in the panel applies without a
/// restart. A token of no known provider is left to the local scheme, which rejects it.
/// </summary>
public sealed class ExternalBearerHandler(IOptionsMonitor<AuthenticationSchemeOptions> options,
                                          ILoggerFactory loggerFactory,
                                          UrlEncoder encoder,
                                          IIdentityProviderRegistry registry,
                                          OidcBearerOptionsCache optionsCache) : AuthenticationHandler<AuthenticationSchemeOptions>(options, loggerFactory, encoder)
{
    private readonly ILoggerFactory _loggerFactory = loggerFactory;

    /// <inheritdoc/>
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var snapshot = await registry.GetAsync(Context.RequestAborted);
        var provider = snapshot.FindOidcByIssuer(StartupExtensions.ReadBearerIssuer(Context));

        if (provider is null)
            return await Context.AuthenticateAsync(JwtBearerDefaults.AuthenticationScheme);

        JwtBearerOptions providerOptions;

        try
        {
            providerOptions = optionsCache.GetFor(provider);
        }
        catch (InvalidOperationException ex)
        {
            Logger.LogError(ex, "The settings of OIDC provider {Name} cannot be used.", provider.Name);

            return AuthenticateResult.Fail("The identity provider is misconfigured.");
        }

        // The regular JWT handler does the validation; only its options come from the provider.
        var handler = new JwtBearerHandler(new FixedOptionsMonitor(providerOptions), _loggerFactory, UrlEncoder);

        await handler.InitializeAsync(new AuthenticationScheme(Scheme.Name, displayName: null, typeof(JwtBearerHandler)), Context);

        return await handler.AuthenticateAsync();
    }

    /// <inheritdoc/>
    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = JwtBearerDefaults.AuthenticationScheme;

        return base.HandleChallengeAsync(properties);
    }

    private sealed class FixedOptionsMonitor(JwtBearerOptions value) : IOptionsMonitor<JwtBearerOptions>
    {
        public JwtBearerOptions CurrentValue => value;

        public JwtBearerOptions Get(string name) => value;

        public IDisposable OnChange(Action<JwtBearerOptions, string> listener) => null;
    }
}
