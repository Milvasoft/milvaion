using FluentValidation;
using Milvaion.Application.Dtos.IdentityProviderDtos;
using Milvaion.Application.Interfaces.Secrets;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Abstractions.Localization;
using Milvasoft.Identity.Concrete.Options;
using System.Text.Json;

namespace Milvaion.Application.Features.IdentityProviders;

/// <summary>
/// Replaces the settings of an identity provider. Its type cannot change. An empty secret keeps the stored one.
/// </summary>
public record UpdateIdentityProviderCommand : ICommand<Guid>
{
    /// <summary>Id of the provider.</summary>
    public Guid Id { get; set; }

    /// <summary>Name shown on the login page.</summary>
    public string Name { get; set; }

    /// <summary>Whether users can sign in through it.</summary>
    public bool Enabled { get; set; }

    /// <summary>Settings of an Oidc provider.</summary>
    public OidcProviderSettingsDto Oidc { get; set; }

    /// <summary>Settings of an Ldap provider.</summary>
    public LdapProviderSettingsDto Ldap { get; set; }

    /// <summary>Local roles granted to provider roles or groups.</summary>
    public List<IdentityProviderRoleMapping> RoleMappings { get; set; } = [];

    /// <inheritdoc/>
    public override string ToString() => $"{nameof(UpdateIdentityProviderCommand)} {{ Id = {Id}, Name = {Name}, Enabled = {Enabled} }}";
}

/// <summary>
/// Identity provider update validations. The settings are validated in the handler, which knows the type.
/// </summary>
public sealed class UpdateIdentityProviderCommandValidator : AbstractValidator<UpdateIdentityProviderCommand>
{
    ///<inheritdoc cref="UpdateIdentityProviderCommandValidator"/>
    public UpdateIdentityProviderCommandValidator(IMilvaLocalizer localizer)
        => RuleFor(c => c).Custom((command, context) =>
        {
            var error = IdentityProviderRules.NamePattern().IsMatch(command.Name?.Trim() ?? string.Empty) ? null : MessageKey.IdentityProviderInvalidName;

            error ??= IdentityProviderRules.ValidateRoleMappings(command.RoleMappings);

            if (error is not null)
                context.AddFailure(localizer[error]);
        });
}

/// <summary>
/// Handles identity provider updates.
/// </summary>
/// <remarks>
/// Deliberately without the [Log] interceptor: the request may carry a secret.
/// </remarks>
[UserActivityTrack(UserActivity.UpdateIdentityProvider, RecordRequest = false)]
public record UpdateIdentityProviderCommandHandler(IMilvaionRepositoryBase<IdentityProvider> ProviderRepository,
                                                   IMilvaionRepositoryBase<Role> RoleRepository,
                                                   ISecretCipher Cipher,
                                                   IIdentityProviderRegistry Registry,
                                                   IExternalIdentityService ExternalIdentityService,
                                                   MilvaIdentityOptions IdentityOptions,
                                                   IMilvaLocalizer Localizer) : IInterceptable, ICommandHandler<UpdateIdentityProviderCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(UpdateIdentityProviderCommand request, CancellationToken cancellationToken)
    {
        if (!Cipher.IsConfigured)
            return Response<Guid>.Error(request.Id, Localizer[MessageKey.IdentityProviderEncryptionKeyMissing]);

        var provider = await ProviderRepository.GetByIdAsync(request.Id, cancellationToken: cancellationToken);

        if (provider is null)
            return Response<Guid>.Error(request.Id, Localizer[MessageKey.IdentityProviderNotFound]);

        var settingsError = provider.Type == ExternalProvider.Oidc ? IdentityProviderRules.ValidateOidc(request.Oidc) : IdentityProviderRules.ValidateLdap(request.Ldap);

        if (settingsError is not null)
            return Response<Guid>.Error(request.Id, Localizer[settingsError]);

        var name = request.Name.Trim();
        var normalizedName = name.ToLowerInvariant();

        if (await ProviderRepository.AnyAsync(p => p.NormalizedName == normalizedName && p.Id != request.Id, cancellationToken: cancellationToken))
            return Response<Guid>.Error(request.Id, Localizer[MessageKey.IdentityProviderNameTaken]);

        var mappings = IdentityProviderRules.Normalize(request.RoleMappings);
        var unknownRole = await IdentityProviderRules.FindUnknownLocalRoleAsync(RoleRepository, mappings, cancellationToken);

        if (unknownRole is not null)
            return Response<Guid>.Error(request.Id, Localizer[MessageKey.IdentityProviderUnknownLocalRole, unknownRole]);

        OidcOptions oidc = null;
        LdapOptions ldap = null;

        if (provider.Type == ExternalProvider.Oidc)
        {
            oidc = request.Oidc.ToOptions(TryDecrypt<OidcOptions>(provider)?.ClientSecret);
        }
        else
        {
            var stored = TryDecrypt<LdapOptions>(provider);

            ldap = request.Ldap.ToOptions(stored?.BindPassword);

            // The stored password is write-only. Sending it to another server would hand it to whoever runs that server.
            if (!string.IsNullOrWhiteSpace(ldap.BindDn) && string.IsNullOrEmpty(request.Ldap.BindPassword) && !IsSameServer(stored, ldap))
                return Response<Guid>.Error(request.Id, Localizer[MessageKey.IdentityProviderBindPasswordRequired]);
        }

        var candidate = new ResolvedIdentityProvider { Id = provider.Id, Type = provider.Type, Name = name, Enabled = request.Enabled, Oidc = oidc, Ldap = ldap };
        var conflict = IdentityProviderRules.FindConflict(candidate, await Registry.GetAsync(cancellationToken), IdentityProviderRules.LocalIssuer(IdentityOptions));

        if (conflict is not null)
            return Response<Guid>.Error(request.Id, Localizer[conflict]);

        provider.Name = name;
        provider.NormalizedName = normalizedName;
        provider.Enabled = request.Enabled;
        provider.RoleMappings = mappings;

        if (oidc is not null)
            IdentityProviderSettings.Encrypt(Cipher, provider, oidc);
        else
            IdentityProviderSettings.Encrypt(Cipher, provider, ldap);

        await ProviderRepository.UpdateAsync(provider, cancellationToken);

        await Registry.InvalidateAsync(cancellationToken);
        await ExternalIdentityService.InvalidateAllAsync(cancellationToken);

        return Response<Guid>.Success(provider.Id);
    }

    private static bool IsSameServer(LdapOptions stored, LdapOptions updated)
        => stored is not null
           && string.Equals(stored.Host, updated.Host, StringComparison.OrdinalIgnoreCase)
           && stored.Port == updated.Port
           && stored.UseSsl == updated.UseSsl;

    // Settings encrypted with a key that is gone can only be replaced.
    private T TryDecrypt<T>(IdentityProvider provider) where T : class
    {
        try
        {
            return IdentityProviderSettings.Decrypt<T>(Cipher, provider);
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException)
        {
            return null;
        }
    }
}
