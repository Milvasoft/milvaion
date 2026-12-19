using MediatR;
using Fulow.Application.Features.MetricReports.GetMetricReportDetail;
using Fulow.Application.Features.ScheduledJobs.GetJobOccurrenceLogList;
using Fulow.Application.Features.ScheduledJobs.GetJobOccurrenceLogSummary;
using System.Text.Json;

namespace Fulow.Application.Features.Ai.Summaries;

/// <summary>
/// Collects and masks what is to be summarized, through the queries the pages use.
/// </summary>
public class SummarySource(ISender sender, ProjectSecretMasking masking, IProjectContext projectContext)
{
    private const int _maxLogs = 200;

    private const string _logTask = """
        You summarize log lines of a job scheduler for an operator. Say what stands out: errors and warnings by frequency, what they have in common, when they started, and what deserves attention first. Quote short pieces of the data as evidence. The counts cover the whole range; the lines are only the latest ones.
        """;

    private const string _reportTask = """
        You summarize a metric report of a job scheduler for an operator. Say what it shows in a few sentences, name the jobs, workers or workflows that stand out with their numbers, and say what deserves attention. Do not invent causes the numbers do not show.
        """;

    /// <summary>
    /// The text to send, or null when there is nothing to summarize.
    /// </summary>
    public async Task<UntrustedDataPrompt> CollectAsync(AiSummaryRequest request, CancellationToken cancellationToken)
    {
        var sections = await CollectSectionsAsync(request, cancellationToken);

        if (sections == null)
            return null;

        return request.Kind == AiSummaryKind.Report
            ? UntrustedDataPrompt.Build(_reportTask, "What does this report show?", sections)
            : UntrustedDataPrompt.Build(_logTask, "What do these logs show?", sections);
    }

    /// <summary>
    /// The masked sections of what is to be summarized, or null when there is nothing. Logs need a start and an end.
    /// </summary>
    public async Task<List<(string Name, string Text, int MaxLength, bool KeepEnd)>> CollectSectionsAsync(AiSummaryRequest request, CancellationToken cancellationToken)
    {
        await masking.LearnAsync(projectContext.ProjectId, null, cancellationToken);

        return request.Kind == AiSummaryKind.Report ? await ReportAsync(request, cancellationToken) : await LogsAsync(request, cancellationToken);
    }

    private async Task<List<(string Name, string Text, int MaxLength, bool KeepEnd)>> ReportAsync(AiSummaryRequest request, CancellationToken cancellationToken)
    {
        var report = (await sender.Send(new GetMetricReportDetailQuery { Id = request.ReportId.Value }, cancellationToken)).Data;

        if (report == null)
            return null;

        return
        [
            ("report", masking.Mask($"{report.DisplayName} ({report.MetricType})\n{report.Description}\nPeriod: {report.PeriodStartTime:O} to {report.PeriodEndTime:O}\nGenerated: {report.GeneratedAt:O}"), 2_000, false),
            ("values", masking.Mask(report.Data), 30_000, false)
        ];
    }

    private async Task<List<(string Name, string Text, int MaxLength, bool KeepEnd)>> LogsAsync(AiSummaryRequest request, CancellationToken cancellationToken)
    {
        var logs = (await sender.Send(new GetJobOccurrenceLogListQuery
        {
            JobId = request.JobId,
            Level = request.Level,
            SearchTerm = request.SearchTerm,
            Since = request.Since,
            Until = request.Until,
            RowCount = _maxLogs
        }, cancellationToken)).Data?.Logs;

        if (logs == null || logs.Count == 0)
            return null;

        var counts = (await sender.Send(new GetJobOccurrenceLogSummaryQuery
        {
            JobId = request.JobId,
            Level = request.Level,
            SearchTerm = request.SearchTerm,
            Since = request.Since,
            Until = request.Until
        }, cancellationToken)).Data;

        var lines = string.Join('\n', logs.OrderBy(l => l.Timestamp).ThenBy(l => l.Id).Select(l => $"{l.Timestamp:O} [{l.Level}] {l.Message}"));

        return
        [
            ("range", $"{request.Since:O} to {request.Until:O}", 200, false),
            ("counts", masking.Mask(JsonSerializer.Serialize(counts)), 12_000, false),
            ("latest lines", masking.Mask(lines), 24_000, true)
        ];
    }
}
