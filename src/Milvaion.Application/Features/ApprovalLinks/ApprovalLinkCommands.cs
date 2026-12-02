using FluentValidation;
using Microsoft.AspNetCore.Http;
using Milvaion.Application.Interfaces.Approvals;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Abstractions.Localization;

namespace Milvaion.Application.Features.ApprovalLinks;

/// <summary>
/// Reads what an approval link is about. Changes nothing.
/// </summary>
public record ViewApprovalLinkCommand : ICommand<ApprovalLinkView>
{
    /// <summary>The token of the link.</summary>
    public string Token { get; set; }

    /// <inheritdoc/>
    public override string ToString() => nameof(ViewApprovalLinkCommand);
}

/// <summary>
/// Answers an approval with a link.
/// </summary>
public record RespondToApprovalLinkCommand : ICommand<bool>
{
    /// <summary>The token of the link.</summary>
    public string Token { get; set; }

    /// <summary>The answer. Required, so that an incomplete request never counts as one.</summary>
    public bool? Approved { get; set; }

    /// <summary>Comment.</summary>
    public string Comment { get; set; }

    /// <inheritdoc/>
    public override string ToString() => $"{nameof(RespondToApprovalLinkCommand)} {{ Approved = {Approved} }}";
}

/// <summary>
/// Answer validations.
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
/// Handles <see cref="ViewApprovalLinkCommand"/>.
/// </summary>
/// <remarks>
/// Deliberately without the [Log] interceptor: the token answers the approval. Every refusal reads the same, so a link does
/// not reveal why it cannot be used.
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
/// Handles <see cref="RespondToApprovalLinkCommand"/>.
/// </summary>
/// <remarks>
/// Deliberately without the [Log] interceptor, as above.
/// </remarks>
public record RespondToApprovalLinkCommandHandler(IApprovalLinkService ApprovalLinks,
                                                  IHttpContextAccessor HttpContextAccessor,
                                                  IMilvaLocalizer Localizer) : IInterceptable, ICommandHandler<RespondToApprovalLinkCommand, bool>
{
    /// <inheritdoc/>
    public async Task<Response<bool>> Handle(RespondToApprovalLinkCommand request, CancellationToken cancellationToken)
    {
        var accepted = await ApprovalLinks.RespondAsync(request.Token, request.Approved == true, request.Comment, HttpContextAccessor.HttpContext?.GetIpAddress(), cancellationToken);

        return accepted ? Response<bool>.Success(true) : Response<bool>.Error(false, Localizer[MessageKey.ApprovalLinkUnusable]);
    }
}
