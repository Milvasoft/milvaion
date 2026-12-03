using FluentValidation;
using Microsoft.AspNetCore.Http;
using Milvaion.Application.Interfaces.Approvals;
using Milvaion.Application.Utils.Projects;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Abstractions.Localization;
using System.Globalization;
using System.Security.Claims;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.ApprovalLinks;

/// <summary>
/// Reads what an approval link shows to a visitor who is not signed in. Changes nothing.
/// </summary>
public record ViewApprovalLinkCommand : ICommand<ApprovalLinkView>
{
    /// <summary>The token of the link.</summary>
    [LogMasked]
    public string Token { get; set; }

    /// <inheritdoc/>
    public override string ToString() => nameof(ViewApprovalLinkCommand);
}

/// <summary>
/// Reads what an approval link shows to the signed-in user. Changes nothing.
/// </summary>
public record OpenApprovalLinkCommand : ICommand<ApprovalLinkView>
{
    /// <summary>The token of the link.</summary>
    [LogMasked]
    public string Token { get; set; }

    /// <inheritdoc/>
    public override string ToString() => nameof(OpenApprovalLinkCommand);
}

/// <summary>
/// An answer given with a link.
/// </summary>
public interface IApprovalLinkAnswer
{
    /// <summary>The answer. Required, so that an incomplete request never counts as one.</summary>
    bool? Approved { get; }

    /// <summary>Comment.</summary>
    string Comment { get; }
}

/// <summary>
/// Answers as the signed-in user.
/// </summary>
public record RespondToApprovalLinkCommand : ICommand<bool>, IApprovalLinkAnswer
{
    /// <summary>The token of the link.</summary>
    [LogMasked]
    public string Token { get; set; }

    /// <inheritdoc/>
    public bool? Approved { get; set; }

    /// <inheritdoc/>
    public string Comment { get; set; }

    /// <inheritdoc/>
    public override string ToString() => $"{nameof(RespondToApprovalLinkCommand)} {{ Approved = {Approved} }}";
}

/// <summary>
/// Answers without a sign-in, where the approval allows it.
/// </summary>
public record RespondAsApprovalLinkCommand : ICommand<bool>, IApprovalLinkAnswer
{
    /// <summary>The token of the link.</summary>
    [LogMasked]
    public string Token { get; set; }

    /// <inheritdoc/>
    public bool? Approved { get; set; }

    /// <inheritdoc/>
    public string Comment { get; set; }

    /// <inheritdoc/>
    public override string ToString() => $"{nameof(RespondAsApprovalLinkCommand)} {{ Approved = {Approved} }}";
}

/// <summary>
/// Validations of <see cref="RespondToApprovalLinkCommand"/>.
/// </summary>
public sealed class RespondToApprovalLinkCommandValidator : AbstractValidator<RespondToApprovalLinkCommand>
{
    ///<inheritdoc cref="RespondToApprovalLinkCommandValidator"/>
    public RespondToApprovalLinkCommandValidator(IMilvaLocalizer localizer)
    {
        RuleFor(c => c.Approved).NotNull().WithMessage(localizer[MessageKey.ApprovalLinkUnusable]);
        RuleFor(c => c.Comment).MaximumLength(2000);
    }
}

/// <summary>
/// Validations of <see cref="RespondAsApprovalLinkCommand"/>.
/// </summary>
public sealed class RespondAsApprovalLinkCommandValidator : AbstractValidator<RespondAsApprovalLinkCommand>
{
    ///<inheritdoc cref="RespondAsApprovalLinkCommandValidator"/>
    public RespondAsApprovalLinkCommandValidator(IMilvaLocalizer localizer)
    {
        RuleFor(c => c.Approved).NotNull().WithMessage(localizer[MessageKey.ApprovalLinkUnusable]);
        RuleFor(c => c.Comment).MaximumLength(2000);
    }
}

/// <summary>
/// Handles <see cref="ViewApprovalLinkCommand"/>.
/// </summary>
/// <remarks>
/// None of these handlers has the [Log] interceptor: the token is a credential.
/// </remarks>
public record ViewApprovalLinkCommandHandler(IApprovalLinkService ApprovalLinks, IMilvaLocalizer Localizer) : IInterceptable, ICommandHandler<ViewApprovalLinkCommand, ApprovalLinkView>
{
    /// <inheritdoc/>
    public async Task<Response<ApprovalLinkView>> Handle(ViewApprovalLinkCommand request, CancellationToken cancellationToken)
    {
        var view = await ApprovalLinks.ViewAsync(request.Token, cancellationToken);

        return view is null ? Response<ApprovalLinkView>.Error(null, Localizer[MessageKey.ApprovalLinkUnusable]) : Response<ApprovalLinkView>.Success(view);
    }
}

/// <summary>
/// Handles <see cref="OpenApprovalLinkCommand"/>.
/// </summary>
public record OpenApprovalLinkCommandHandler(IApprovalLinkService ApprovalLinks,
                                             IHttpContextAccessor HttpContextAccessor,
                                             IMilvaLocalizer Localizer) : IInterceptable, ICommandHandler<OpenApprovalLinkCommand, ApprovalLinkView>
{
    /// <inheritdoc/>
    public async Task<Response<ApprovalLinkView>> Handle(OpenApprovalLinkCommand request, CancellationToken cancellationToken)
    {
        if (ApprovalLinkRequest.UserIdOf(HttpContextAccessor) is not { } userId)
            return Response<ApprovalLinkView>.Error(null, Localizer[MessageKey.ApprovalLinkSignInRequired]);

        var (outcome, view) = await ApprovalLinks.OpenAsync(request.Token, userId, cancellationToken);

        return outcome == ApprovalLinkOutcome.Accepted ? Response<ApprovalLinkView>.Success(view) : Response<ApprovalLinkView>.Error(null, Localizer[ApprovalLinkRequest.MessageOf(outcome)]);
    }
}

/// <summary>
/// Handles <see cref="RespondToApprovalLinkCommand"/>.
/// </summary>
public record RespondToApprovalLinkCommandHandler(IApprovalLinkService ApprovalLinks,
                                                  IHttpContextAccessor HttpContextAccessor,
                                                  IMilvaLocalizer Localizer) : IInterceptable, ICommandHandler<RespondToApprovalLinkCommand, bool>
{
    /// <inheritdoc/>
    public async Task<Response<bool>> Handle(RespondToApprovalLinkCommand request, CancellationToken cancellationToken)
    {
        if (ApprovalLinkRequest.UserIdOf(HttpContextAccessor) is not { } userId)
            return Response<bool>.Error(false, Localizer[MessageKey.ApprovalLinkSignInRequired]);

        var outcome = await ApprovalLinks.RespondAsUserAsync(request.Token,
                                                             userId,
                                                             HttpContextAccessor.HttpContext.User.Identity?.Name,
                                                             ApprovalLinkRequest.AnswerOf(request, HttpContextAccessor),
                                                             cancellationToken);

        return outcome == ApprovalLinkOutcome.Accepted ? Response<bool>.Success(true) : Response<bool>.Error(false, Localizer[ApprovalLinkRequest.MessageOf(outcome)]);
    }
}

/// <summary>
/// Handles <see cref="RespondAsApprovalLinkCommand"/>.
/// </summary>
public record RespondAsApprovalLinkCommandHandler(IApprovalLinkService ApprovalLinks,
                                                  IHttpContextAccessor HttpContextAccessor,
                                                  IMilvaLocalizer Localizer) : IInterceptable, ICommandHandler<RespondAsApprovalLinkCommand, bool>
{
    /// <inheritdoc/>
    public async Task<Response<bool>> Handle(RespondAsApprovalLinkCommand request, CancellationToken cancellationToken)
    {
        var outcome = await ApprovalLinks.RespondAsLinkAsync(request.Token, ApprovalLinkRequest.AnswerOf(request, HttpContextAccessor), cancellationToken);

        return outcome == ApprovalLinkOutcome.Accepted ? Response<bool>.Success(true) : Response<bool>.Error(false, Localizer[ApprovalLinkRequest.MessageOf(outcome)]);
    }
}

internal static class ApprovalLinkRequest
{
    /// <summary>Id of the signed-in user. Null for an api key, which is not a person.</summary>
    public static int? UserIdOf(IHttpContextAccessor accessor)
        => int.TryParse(accessor.HttpContext?.User.FindFirstValue(MilvaionClaimTypes.UserId), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;

    public static ApprovalAnswer AnswerOf(IApprovalLinkAnswer command, IHttpContextAccessor accessor)
        => new(command.Approved == true, command.Comment, accessor.HttpContext?.GetIpAddress());

    public static string MessageOf(ApprovalLinkOutcome outcome) => outcome switch
    {
        ApprovalLinkOutcome.NotAllowed => MessageKey.ApprovalLinkNotAllowed,
        ApprovalLinkOutcome.SignInRequired => MessageKey.ApprovalLinkSignInRequired,
        _ => MessageKey.ApprovalLinkUnusable
    };
}
