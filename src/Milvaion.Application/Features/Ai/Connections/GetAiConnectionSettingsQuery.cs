using Microsoft.AspNetCore.Http;
using Milvaion.Application.Dtos.AiConnectionDtos;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Features.Ai.Connections;

/// <summary>
/// Reports what the caller may change on the connections page.
/// </summary>
public record GetAiConnectionSettingsQuery : IQuery<AiConnectionSettingsDto>;

/// <summary>
/// Handles <see cref="GetAiConnectionSettingsQuery"/>.
/// </summary>
public class GetAiConnectionSettingsQueryHandler(IHttpContextAccessor httpContextAccessor) : IInterceptable, IQueryHandler<GetAiConnectionSettingsQuery, AiConnectionSettingsDto>
{
    /// <inheritdoc/>
    public Task<Response<AiConnectionSettingsDto>> Handle(GetAiConnectionSettingsQuery request, CancellationToken cancellationToken)
        => Task.FromResult(Response<AiConnectionSettingsDto>.Success(new AiConnectionSettingsDto { CanChooseSecretTarget = httpContextAccessor.CanChooseSecretTarget(), CanAllowPrivateAddress = httpContextAccessor.CanAllowPrivateAddress() }));
}
