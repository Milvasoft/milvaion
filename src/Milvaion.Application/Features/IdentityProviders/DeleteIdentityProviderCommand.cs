using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Abstractions.Localization;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.IdentityProviders;

/// <summary>
/// Deletes an identity provider. Its users stay, but can no longer sign in. A configuration provider of the same name
/// takes effect again.
/// </summary>
public record DeleteIdentityProviderCommand : ICommand<Guid>
{
    /// <summary>Id of the provider.</summary>
    public Guid ProviderId { get; set; }
}

/// <summary>
/// Handles identity provider deletion.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.DeleteIdentityProvider)]
public record DeleteIdentityProviderCommandHandler(IMilvaionRepositoryBase<IdentityProvider> ProviderRepository,
                                                   IIdentityProviderRegistry Registry,
                                                   IExternalIdentityService ExternalIdentityService,
                                                   IMilvaLocalizer Localizer) : IInterceptable, ICommandHandler<DeleteIdentityProviderCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(DeleteIdentityProviderCommand request, CancellationToken cancellationToken)
    {
        var provider = await ProviderRepository.GetByIdAsync(request.ProviderId, cancellationToken: cancellationToken);

        if (provider is null)
            return Response<Guid>.Error(request.ProviderId, Localizer[MessageKey.IdentityProviderNotFound]);

        await ProviderRepository.DeleteAsync(provider, cancellationToken: cancellationToken);

        await Registry.InvalidateAsync(cancellationToken);
        await ExternalIdentityService.InvalidateAllAsync(cancellationToken);

        return Response<Guid>.Success(request.ProviderId);
    }
}
