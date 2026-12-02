using Milvaion.Application.Dtos.IdentityProviderDtos;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Abstractions.Localization;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.IdentityProviders;

/// <summary>
/// Tests a saved provider, enabled or not. Only saved settings can be tested, so every address it contacts was stored by a
/// super admin and is on record.
/// </summary>
public record TestIdentityProviderCommand : ICommand<IdentityProviderTestResultDto>
{
    /// <summary>Id of the provider.</summary>
    public Guid ProviderId { get; set; }
}

/// <summary>
/// Handles the provider test.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.TestIdentityProvider)]
public record TestIdentityProviderCommandHandler(IIdentityProviderRegistry Registry,
                                                 IIdentityProviderTester Tester,
                                                 IMilvaLocalizer Localizer) : IInterceptable, ICommandHandler<TestIdentityProviderCommand, IdentityProviderTestResultDto>
{
    /// <inheritdoc/>
    public async Task<Response<IdentityProviderTestResultDto>> Handle(TestIdentityProviderCommand request, CancellationToken cancellationToken)
    {
        var provider = (await Registry.GetAsync(cancellationToken)).Providers.FirstOrDefault(p => p.Id is not null && p.Id == request.ProviderId);

        if (provider is null)
            return Response<IdentityProviderTestResultDto>.Error(null, Localizer[MessageKey.IdentityProviderNotFound]);

        var outcome = await Tester.TestAsync(provider, cancellationToken);

        return Response<IdentityProviderTestResultDto>.Success(new IdentityProviderTestResultDto
        {
            Success = outcome is IdentityProviderTestOutcome.Success or IdentityProviderTestOutcome.ReachableOnly,
            Outcome = outcome.ToString(),
            Message = Localizer[$"IdentityProviderTest.{outcome}"]
        });
    }
}
