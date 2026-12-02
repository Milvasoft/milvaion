using FluentValidation;

namespace Milvaion.Application.Features.Ai.Summaries;

/// <summary>
/// What to summarize.
/// </summary>
public enum AiSummaryKind
{
    /// <summary>Log lines of a time range.</summary>
    Logs = 0,

    /// <summary>A metric report.</summary>
    Report = 1
}

/// <summary>
/// What to summarize, with the filters of the page it is asked from.
/// </summary>
public abstract record AiSummaryRequest
{
    /// <summary>Logs or a report.</summary>
    public AiSummaryKind Kind { get; set; }

    /// <summary>The report.</summary>
    public Guid? ReportId { get; set; }

    /// <summary>Only logs of this job.</summary>
    public Guid? JobId { get; set; }

    /// <summary>Only logs of this level.</summary>
    public string Level { get; set; }

    /// <summary>Only logs with this text.</summary>
    public string SearchTerm { get; set; }

    /// <summary>Start of the logs (UTC). A day before the end when empty.</summary>
    public DateTime? Since { get; set; }

    /// <summary>End of the logs (UTC). Half a minute ago when empty, so that lines still on their way do not change it.</summary>
    public DateTime? Until { get; set; }
}

/// <summary>
/// Validations shared by the preview and the summary.
/// </summary>
public abstract class AiSummaryRequestValidator<T> : AbstractValidator<T> where T : AiSummaryRequest
{
    ///<inheritdoc cref="AiSummaryRequestValidator{T}"/>
    protected AiSummaryRequestValidator()
    {
        RuleFor(r => r.Kind).IsInEnum().WithMessage("Kind is not valid.");
        RuleFor(r => r.ReportId).NotEmpty().When(r => r.Kind == AiSummaryKind.Report).WithMessage("Report id is required.");
        RuleFor(r => r.SearchTerm).MaximumLength(500).WithMessage("The search text is too long.");
        RuleFor(r => r).Must(r => r.Since == null || r.Until == null || r.Since < r.Until).WithMessage("The start must be before the end.");
    }
}
