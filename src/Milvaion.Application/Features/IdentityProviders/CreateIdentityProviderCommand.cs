using FluentValidation;
using Milvaion.Application.Dtos.IdentityProviderDtos;
using Milvaion.Application.Interfaces.Secrets;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Abstractions.Localization;
using Milvasoft.Identity.Concrete.Options;

namespace Milvaion.Application.Features.IdentityProviders;

/// <summary>
/// Creates an identity provider.
/// </summary>
public record CreateIdentityProviderCommand : ICommand<Guid>
{
    /// <summary>Oidc or Ldap.</summary>
    public ExternalProvider Type { get; set; }

    /// <summary>Name shown on the login page.</summary>
    public string Name { get; set; }

    /// <summary>Whether users can sign in through it.</summary>
    public bool Enabled { get; set; }

    /// <summary>Settings when the type is Oidc.</summary>
    public OidcProviderSettingsDto Oidc { get; set; }

    /// <summary>Settings when the type is Ldap.</summary>
    public LdapProviderSettingsDto Ldap { get; set; }

    /// <summary>Local roles granted to provider roles or groups.</summary>
    public List<IdentityProviderRoleMapping> RoleMappings { get; set; } = [];

    /// <inheritdoc/>
    public override string ToString() => $"{nameof(CreateIdentityProviderCommand)} {{ Type = {Type}, Name = {Name}, Enabled = {Enabled} }}";
}

/// <summary>
/// Identity provider creation validations.
/// </summary>
public sealed class CreateIdentityProviderCommandValidator : AbstractValidator<CreateIdentityProviderCommand>
{
    ///<inheritdoc cref="CreateIdentityProviderCommandValidator"/>
    public CreateIdentityProviderCommandValidator(IMilvaLocalizer localizer)
        => RuleFor(c => c).Custom((command, context) =>
        {
            var error = IdentityProviderRules.NamePattern().IsMatch(command.Name?.Trim() ?? string.Empty) ? null : MessageKey.IdentityProviderInvalidName;

            error ??= command.Type switch
            {
                ExternalProvider.Oidc => IdentityProviderRules.ValidateOidc(command.Oidc),
                ExternalProvider.Ldap => IdentityProviderRules.ValidateLdap(command.Ldap),
                _ => MessageKey.IdentityProviderInvalidType
            };

            error ??= IdentityProviderRules.ValidateRoleMappings(command.RoleMappings);

            if (error is not null)
                context.AddFailure(localizer[error]);
        });
}

/// <summary>
/// Handles identity provider creation.
/// </summary>
/// <remarks>
/// Deliberately without the [Log] interceptor: the request may carry a secret.
/// </remarks>
[UserActivityTrack(UserActivity.CreateIdentityProvider, RecordRequest = false)]
public record CreateIdentityProviderCommandHandler(IMilvaionRepositoryBase<IdentityProvider> ProviderRepository,
                                                   IMilvaionRepositoryBase<Role> RoleRepository,
                                                   ISecretCipher Cipher,
                                                   IIdentityProviderRegistry Registry,
                                                   IExternalIdentityService ExternalIdentityService,
                                                   MilvaIdentityOptions IdentityOptions,
                                                   IMilvaLocalizer Localizer) : IInterceptable, ICommandHandler<CreateIdentityProviderCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(CreateIdentityProviderCommand request, CancellationToken cancellationToken)
    {
        if (!Cipher.IsConfigured)
            return Response<Guid>.Error(default, Localizer[MessageKey.IdentityProviderEncryptionKeyMissing]);

        var name = request.Name.Trim();
        var normalizedName = name.ToLowerInvariant();

        if (await ProviderRepository.AnyAsync(p => p.NormalizedName == normalizedName, cancellationToken: cancellationToken))
            return Response<Guid>.Error(default, Localizer[MessageKey.IdentityProviderNameTaken]);

        var mappings = IdentityProviderRules.Normalize(request.RoleMappings);
        var unknownRole = await IdentityProviderRules.FindUnknownLocalRoleAsync(RoleRepository, mappings, cancellationToken);

        if (unknownRole is not null)
            return Response<Guid>.Error(default, Localizer[MessageKey.IdentityProviderUnknownLocalRole, unknownRole]);

        var provider = new IdentityProvider
        {
            Id = Guid.CreateVersion7(),
            Type = request.Type,
            Name = name,
            NormalizedName = normalizedName,
            Enabled = request.Enabled,
            RoleMappings = mappings
        };

        var oidc = request.Type == ExternalProvider.Oidc ? request.Oidc.ToOptions(null) : null;
        var ldap = request.Type == ExternalProvider.Ldap ? request.Ldap.ToOptions(null) : null;

        var candidate = new ResolvedIdentityProvider { Id = provider.Id, Type = provider.Type, Name = name, Enabled = provider.Enabled, Oidc = oidc, Ldap = ldap };
        var conflict = IdentityProviderRules.FindConflict(candidate, await Registry.GetAsync(cancellationToken), IdentityProviderRules.LocalIssuer(IdentityOptions));

        if (conflict is not null)
            return Response<Guid>.Error(default, Localizer[conflict]);

        if (oidc is not null)
            IdentityProviderSettings.Encrypt(Cipher, provider, oidc);
        else
            IdentityProviderSettings.Encrypt(Cipher, provider, ldap);

        await ProviderRepository.AddAsync(provider, cancellationToken);

        await Registry.InvalidateAsync(cancellationToken);
        await ExternalIdentityService.InvalidateAllAsync(cancellationToken);

        return Response<Guid>.Success(provider.Id);
    }
}
