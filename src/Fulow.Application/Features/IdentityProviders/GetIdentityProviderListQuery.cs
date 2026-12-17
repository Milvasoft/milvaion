using Fulow.Application.Dtos.IdentityProviderDtos;
using Fulow.Application.Interfaces.Secrets;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Fulow.Application.Features.IdentityProviders;

/// <summary>
/// Lists the identity providers, including the read-only ones from the configuration files. Secrets are never returned.
/// </summary>
public record GetIdentityProviderListQuery : IQuery<IdentityProviderListDto>;

/// <summary>
/// Handles <see cref="GetIdentityProviderListQuery"/>.
/// </summary>
public class GetIdentityProviderListQueryHandler(IIdentityProviderRegistry registry, ISecretCipher cipher) : IInterceptable, IQueryHandler<GetIdentityProviderListQuery, IdentityProviderListDto>
{
    /// <inheritdoc/>
    public async Task<Response<IdentityProviderListDto>> Handle(GetIdentityProviderListQuery request, CancellationToken cancellationToken)
    {
        var snapshot = await registry.GetAsync(cancellationToken);

        return Response<IdentityProviderListDto>.Success(new IdentityProviderListDto
        {
            EncryptionConfigured = cipher.IsConfigured,
            Providers = [.. snapshot.Providers.Select(IdentityProviderDto.From)]
        });
    }
}
