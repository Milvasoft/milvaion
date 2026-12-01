using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Milvaion.Application.Dtos.SecretDtos;
using Milvaion.Application.Interfaces.Secrets;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Components.Rest.Request;
using Milvasoft.Core.Abstractions;
using System.Linq.Expressions;

namespace Milvaion.Application.Features.Secrets;

/// <summary>
/// Lists the database secrets of the current project. Values are never returned.
/// </summary>
public record GetSecretListQuery : ListRequest, IListRequestQuery<SecretListDto>
{
    /// <summary>
    /// Free text search over names and descriptions.
    /// </summary>
    public string SearchTerm { get; set; }
}

/// <summary>
/// Handles the secret list.
/// </summary>
public class GetSecretListQueryHandler(IMilvaionRepositoryBase<ProjectSecret> secretRepository) : IInterceptable, IListQueryHandler<GetSecretListQuery, SecretListDto>
{
    /// <inheritdoc/>
    public Task<ListResponse<SecretListDto>> Handle(GetSecretListQuery request, CancellationToken cancellationToken)
    {
        Expression<Func<ProjectSecret, bool>> predicate = null;

        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var searchTerm = request.SearchTerm.ToContainsPattern();

            predicate = s => EF.Functions.ILike(s.Name, searchTerm, MilvaionExtensions.LikeEscapeCharacter)
                             || EF.Functions.ILike(s.Description, searchTerm, MilvaionExtensions.LikeEscapeCharacter);
        }

        return secretRepository.GetAllAsync(request, condition: predicate, projection: SecretListDto.Projection, cancellationToken: cancellationToken);
    }
}

/// <summary>
/// Reports whether database secrets are usable on this instance.
/// </summary>
public record GetSecretSettingsQuery : IQuery<SecretSettingsDto>;

/// <summary>
/// Handles <see cref="GetSecretSettingsQuery"/>.
/// </summary>
public class GetSecretSettingsQueryHandler(ISecretCipher cipher, IOptionsMonitor<SecretsOptions> options) : IInterceptable, IQueryHandler<GetSecretSettingsQuery, SecretSettingsDto>
{
    /// <inheritdoc/>
    public Task<Response<SecretSettingsDto>> Handle(GetSecretSettingsQuery request, CancellationToken cancellationToken)
    {
        string keyId = null;

        if (cipher.IsConfigured)
        {
            try
            {
                keyId = cipher.Encrypt(string.Empty, "milvaion-key-probe").KeyId;
            }
            catch (InvalidOperationException)
            {
                // Malformed key: reported as not configured.
            }
        }

        return Task.FromResult(Response<SecretSettingsDto>.Success(new SecretSettingsDto
        {
            EncryptionConfigured = keyId != null,
            CurrentKeyId = keyId,
            ProviderOrder = options.CurrentValue.Providers ?? []
        }));
    }
}
