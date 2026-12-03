using Milvaion.Application.Dtos.SettingsDtos;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Features.Settings.GetPublicSettings;

/// <summary>
/// Handles the public settings query. Returns non-secret branding text and the sign-in options.
/// </summary>
/// <param name="settingsProvider"></param>
/// <param name="identityProviderRegistry"></param>
public class GetPublicSettingsQueryHandler(ISettingsProvider settingsProvider, IIdentityProviderRegistry identityProviderRegistry) : IInterceptable, IQueryHandler<GetPublicSettingsQuery, PublicSettingsDto>
{
    private readonly ISettingsProvider _settingsProvider = settingsProvider;
    private readonly IIdentityProviderRegistry _identityProviderRegistry = identityProviderRegistry;

    /// <inheritdoc/>
    public async Task<Response<PublicSettingsDto>> Handle(GetPublicSettingsQuery request, CancellationToken cancellationToken)
    {
        var settings = await _settingsProvider.GetAsync(cancellationToken);
        var branding = settings.Branding ?? new BrandingSettings();
        var providers = await _identityProviderRegistry.GetAsync(cancellationToken);
        var oidcProviders = providers.UsableOidc.Select(p => new PublicOidcDto { Enabled = true, Name = p.Name, Authority = p.Oidc.Authority, ClientId = p.Oidc.ClientId, EndProviderSession = p.Oidc.EndProviderSession }).ToList();

        return Response<PublicSettingsDto>.Success(new PublicSettingsDto
        {
            Title = branding.Title,
            Subtitle = branding.Subtitle,
            Oidc = oidcProviders.FirstOrDefault() ?? new PublicOidcDto(),
            OidcProviders = oidcProviders,
            Ldap = new PublicLdapDto
            {
                Enabled = providers.UsableLdap is not null,
                Name = providers.UsableLdap?.Name
            }
        });
    }
}
