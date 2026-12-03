using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Milvaion.Application.Features.IdentityProviders;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Domain;
using Milvaion.Infrastructure.Persistence.Context;
using System.Text.Json;

namespace Milvaion.Infrastructure.Services.Identity;

/// <inheritdoc cref="IIdentityProviderRegistry"/>
public sealed class IdentityProviderRegistry(IServiceScopeFactory scopeFactory,
                                             MilvaionConfig config,
                                             ISecretCipher cipher,
                                             ISignalBus signals,
                                             ILogger<IdentityProviderRegistry> logger) : InvalidatedCache<IdentityProviderSnapshot>("milvaion:identity-providers:invalidated", signals, logger), IIdentityProviderRegistry
{
    /// <inheritdoc/>
    protected override async Task<IdentityProviderSnapshot> LoadAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();

        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        // Ids are version 7, so this is creation order.
        var rows = await dbContext.IdentityProviders.AsNoTracking().OrderBy(p => p.Id).ToListAsync(cancellationToken);

        return IdentityProviderSnapshot.Build(config?.Authentication, rows.Select(Resolve));
    }

    private ResolvedIdentityProvider Resolve(IdentityProvider row)
    {
        OidcOptions oidc = null;
        LdapOptions ldap = null;

        try
        {
            if (row.Type == ExternalProvider.Oidc)
            {
                oidc = IdentityProviderSettings.Decrypt<OidcOptions>(cipher, row);
                oidc.Enabled = row.Enabled;
                oidc.RoleMappings = RoleMappingResolver.ToDictionary(row.RoleMappings);
                oidc.ProjectMappings = RoleMappingResolver.ToProjectDictionary(row.RoleMappings);
            }
            else if (row.Type == ExternalProvider.Ldap)
            {
                ldap = IdentityProviderSettings.Decrypt<LdapOptions>(cipher, row);
                ldap.Enabled = row.Enabled;
                ldap.RoleMappings = RoleMappingResolver.ToDictionary(row.RoleMappings);
                ldap.ProjectMappings = RoleMappingResolver.ToProjectDictionary(row.RoleMappings);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException)
        {
            // JSON errors can quote the document, which holds secrets.
            Logger.LogWarning("The settings of identity provider {Name} could not be read, so it cannot be used: {Reason}", row.Name, ex is JsonException ? "invalid format" : ex.Message);

            oidc = null;
            ldap = null;
        }

        return new ResolvedIdentityProvider
        {
            Id = row.Id,
            Type = row.Type,
            Name = row.Name,
            Enabled = row.Enabled,
            Oidc = oidc,
            Ldap = ldap,
            RoleMappings = row.RoleMappings ?? [],
            SettingsUnreadable = oidc is null && ldap is null
        };
    }
}
