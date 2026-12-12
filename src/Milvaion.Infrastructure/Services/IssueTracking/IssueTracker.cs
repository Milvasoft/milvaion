using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Milvaion.Application.Dtos.IssueTrackerDtos;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Domain;
using Milvaion.Infrastructure.Persistence.Context;
using Milvaion.Infrastructure.Services.Triggers;
using Milvaion.Infrastructure.Services.Triggers.Sources;
using Milvasoft.Milvaion.Sdk.Domain;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Infrastructure.Services.IssueTracking;

/// <summary>
/// Jira issues of failed executions. Jira is called from the API through a Jira connector connection of the project
/// (<see cref="ConnectorPollingSource.CallAsync"/>): the connection's secrets go into the request there and nowhere else.
/// </summary>
/// <remarks>
/// Failures of one job share an issue while it is open: the first opens it, later ones comment on it. The issue is closed
/// when every failure on it is resolved, and closing it in Jira resolves them.
/// </remarks>
public sealed class IssueTracker(MilvaionDbContext dbContext,
                                 IProjectContext projectContext,
                                 ConnectorPollingSource connectorSource,
                                 ISecretResolver secretResolver,
                                 IssueTrackerQueue queue,
                                 IOptions<AlertingOptions> alertingOptions) : IIssueTracker
{
    /// <summary>Seconds to wait for Jira.</summary>
    public const int TimeoutSeconds = 30;

    /// <summary>Who resolves a failure whose issue was closed in Jira.</summary>
    public const string ResolvedByJira = "Jira";

    /// <inheritdoc/>
    public async Task<IssueTrackerSettingDto> GetSettingAsync(CancellationToken cancellationToken)
    {
        var setting = await dbContext.IssueTrackerSettings.AsNoTracking().FirstOrDefaultAsync(cancellationToken);

        return ToDto(setting);
    }

    /// <inheritdoc/>
    public async Task<IssueTrackerSettingDto> SaveSettingAsync(IssueTrackerSettingDto dto, CancellationToken cancellationToken)
    {
        var jiraProject = dto.JiraProject?.Trim();
        var issueType = string.IsNullOrWhiteSpace(dto.IssueType) ? "Bug" : dto.IssueType.Trim();

        if (dto.IsEnabled)
        {
            if (dto.ConnectionId is not { } connectionId)
                throw new IssueTrackerException("Choose the Jira connection that opens the issues.");

            var connection = await dbContext.ConnectorConnections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == connectionId, cancellationToken);

            if (connection == null || connection.ConnectorKey != "jira")
                throw new IssueTrackerException("The connection must be a Jira connection of this project.");

            if (string.IsNullOrEmpty(jiraProject))
                throw new IssueTrackerException("Enter the key of the Jira project, for example OPS.");
        }

        Check(jiraProject, 50, "The Jira project key");
        Check(issueType, 100, "The issue type");
        Check(dto.Labels?.Trim(), 500, "The labels");
        Check(dto.CloseTransition?.Trim(), 50, "The closing transition");
        Check(dto.WebhookSecretName?.Trim(), 100, "The secret name");

        var setting = await dbContext.IssueTrackerSettings.FirstOrDefaultAsync(cancellationToken);

        // Switched off before it was ever set up: there is nothing to keep.
        if (setting == null && !dto.IsEnabled && dto.ConnectionId == null)
            return ToDto(null);

        if (setting == null)
        {
            setting = new IssueTrackerSetting { Id = Guid.CreateVersion7(), ProjectId = projectContext.ProjectId };
            dbContext.IssueTrackerSettings.Add(setting);
        }

        setting.IsEnabled = dto.IsEnabled;

        if (dto.ConnectionId is { } id)
            setting.ConnectionId = id;

        setting.JiraProject = jiraProject ?? string.Empty;
        setting.IssueType = issueType;
        setting.Labels = Blank(dto.Labels);
        setting.AutoOpen = dto.AutoOpen;
        setting.CloseTransition = Blank(dto.CloseTransition);
        setting.WebhookSecretName = Blank(dto.WebhookSecretName);

        // A disabled setting without a connection keeps whatever it had; a new one needs some connection to be stored.
        if (setting.ConnectionId == Guid.Empty)
            throw new IssueTrackerException("Choose the Jira connection that opens the issues.");

        await dbContext.SaveChangesAsync(cancellationToken);

        return ToDto(setting);
    }

    /// <inheritdoc/>
    public async Task<List<IssueTransitionDto>> ListTransitionsAsync(string issueKey, CancellationToken cancellationToken)
    {
        var setting = await RequireSettingAsync(cancellationToken);

        var body = await CallAsync(setting, "listTransitions", new JsonObject { ["issue"] = issueKey?.Trim() }, cancellationToken);

        return [.. (body?["transitions"] as JsonArray ?? [])
                   .OfType<JsonObject>()
                   .Select(t => new IssueTransitionDto(Text(t["id"]), Text(t["name"])))
                   .Where(t => !string.IsNullOrEmpty(t.Id))];
    }

    /// <inheritdoc/>
    public async Task<List<FailureIssueDto>> GetIssuesAsync(IReadOnlyCollection<Guid> failedOccurrenceIds, CancellationToken cancellationToken)
    {
        if (failedOccurrenceIds == null || failedOccurrenceIds.Count == 0)
            return [];

        var issues = await dbContext.FailureIssues.AsNoTracking()
                                                  .Where(i => failedOccurrenceIds.Contains(i.FailedOccurrenceId))
                                                  .ToListAsync(cancellationToken);

        return [.. issues.Select(FailureIssueDto.From)];
    }

    /// <inheritdoc/>
    public async Task<FailureIssueDto> OpenAsync(Guid failedOccurrenceId, CancellationToken cancellationToken)
    {
        var setting = await RequireSettingAsync(cancellationToken);

        var failure = await dbContext.FailedOccurrences.AsNoTracking().FirstOrDefaultAsync(f => f.Id == failedOccurrenceId, cancellationToken)
                      ?? throw new IssueTrackerException("The failed execution does not exist.");

        var issue = await OpenCoreAsync(setting, failure, cancellationToken);

        if (issue.State == FailureIssueState.Failed)
            throw new IssueTrackerException(issue.LastError ?? "Jira did not open the issue.");

        return FailureIssueDto.From(issue);
    }

    /// <inheritdoc/>
    public void FailuresResolved(IReadOnlyCollection<Guid> failedOccurrenceIds) => queue.FailuresResolved(failedOccurrenceIds);

    /// <summary>
    /// Opens the issue of a stored failure when its project opens issues by itself. Run by <see cref="IssueTrackerWorker"/>.
    /// </summary>
    public async Task AutoOpenAsync(int projectId, Guid failedOccurrenceId, CancellationToken cancellationToken)
    {
        using var scope = projectContext.EnterProjectScope(projectId);

        var setting = await dbContext.IssueTrackerSettings.AsNoTracking().FirstOrDefaultAsync(cancellationToken);

        if (setting is not { IsEnabled: true, AutoOpen: true })
            return;

        var failure = await dbContext.FailedOccurrences.AsNoTracking().FirstOrDefaultAsync(f => f.Id == failedOccurrenceId, cancellationToken);

        if (failure == null || failure.Resolved)
            return;

        await OpenCoreAsync(setting, failure, cancellationToken);
    }

    /// <summary>
    /// Comments on the issues of resolved failures and closes those that have no unresolved failure left. Run by
    /// <see cref="IssueTrackerWorker"/>.
    /// </summary>
    public async Task CommentOnResolvedAsync(IReadOnlyCollection<Guid> failedOccurrenceIds, CancellationToken cancellationToken)
    {
        // The ids come from a request of any project; each project is then handled in its own scope.
        var projects = await dbContext.FailureIssues.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName])
                                                    .Where(i => failedOccurrenceIds.Contains(i.FailedOccurrenceId) && i.State == FailureIssueState.Open)
                                                    .Select(i => i.ProjectId)
                                                    .Distinct()
                                                    .ToListAsync(cancellationToken);

        foreach (var projectId in projects)
        {
            using var scope = projectContext.EnterProjectScope(projectId);

            var setting = await dbContext.IssueTrackerSettings.AsNoTracking().FirstOrDefaultAsync(cancellationToken);

            if (setting is not { IsEnabled: true })
                continue;

            var keys = await dbContext.FailureIssues.Where(i => failedOccurrenceIds.Contains(i.FailedOccurrenceId) && i.State == FailureIssueState.Open && i.IssueKey != null)
                                                    .Select(i => i.IssueKey)
                                                    .Distinct()
                                                    .ToListAsync(cancellationToken);

            foreach (var key in keys)
                await CommentOnResolvedAsync(setting, key, failedOccurrenceIds, cancellationToken);
        }
    }

    /// <inheritdoc/>
    public async Task<int?> HandleWebhookAsync(string projectSlug, string signature, byte[] body, CancellationToken cancellationToken)
    {
        var project = await dbContext.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Slug == projectSlug, cancellationToken);

        if (project == null)
            return null;

        using var scope = projectContext.EnterProjectScope(project.Id);

        var setting = await dbContext.IssueTrackerSettings.AsNoTracking().FirstOrDefaultAsync(cancellationToken);

        if (setting is not { IsEnabled: true } || string.IsNullOrEmpty(setting.WebhookSecretName))
            return null;

        var secret = await ReadSecretAsync(project.Id, setting.WebhookSecretName, cancellationToken);

        if (secret == null || !SignatureMatches(secret, signature, body))
            return null;

        JsonNode payload;

        try
        {
            payload = JsonNode.Parse(body);
        }
        catch (JsonException)
        {
            return 0;
        }

        var key = Text(payload?["issue"]?["key"]);
        var category = Text(payload?["issue"]?["fields"]?["status"]?["statusCategory"]?["key"]);

        if (string.IsNullOrEmpty(key) || category != "done")
            return 0;

        var issues = await dbContext.FailureIssues.Where(i => i.IssueKey == key && i.State != FailureIssueState.Closed).ToListAsync(cancellationToken);

        if (issues.Count == 0)
            return 0;

        foreach (var issue in issues)
            issue.State = FailureIssueState.Closed;

        var ids = issues.Select(i => i.FailedOccurrenceId).ToList();
        var now = DateTime.UtcNow;
        var note = $"Closed in Jira as {key}.";

        var resolved = await dbContext.FailedOccurrences.Where(f => ids.Contains(f.Id) && !f.Resolved)
                                                        .ExecuteUpdateAsync(s => s.SetProperty(f => f.Resolved, true)
                                                                                  .SetProperty(f => f.ResolvedAt, now)
                                                                                  .SetProperty(f => f.ResolvedBy, ResolvedByJira)
                                                                                  .SetProperty(f => f.ResolutionNote, f => f.ResolutionNote ?? note), cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);

        return resolved;
    }

    /// <summary>
    /// Whether a webhook body was signed with the secret: Jira sends <c>X-Hub-Signature: sha256=&lt;hex&gt;</c>.
    /// </summary>
    public static bool SignatureMatches(string secret, string signature, byte[] body)
    {
        if (string.IsNullOrEmpty(signature) || !signature.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase))
            return false;

        byte[] given;

        try
        {
            given = Convert.FromHexString(signature[7..].Trim());
        }
        catch (FormatException)
        {
            return false;
        }

        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body);

        return CryptographicOperations.FixedTimeEquals(expected, given);
    }

    /// <summary>The summary of the issue of a failure: the job and the first line of its error.</summary>
    public static string SummaryOf(FailedOccurrence failure)
    {
        var job = failure.JobDisplayName ?? failure.JobNameInWorker ?? "Job";
        var line = failure.Exception?.Split('\n', 2)[0].Trim();
        var summary = string.IsNullOrEmpty(line) ? $"{job} failed" : $"{job} failed: {line}";

        // Jira refuses a summary over 255 characters or with a line break.
        summary = summary.Replace('\r', ' ').Replace('\n', ' ');

        return summary.Length <= 255 ? summary : summary[..252] + "...";
    }

    /// <summary>The description (Jira wiki text) of the issue of a failure.</summary>
    public static string DescriptionOf(FailedOccurrence failure, string link)
    {
        var exception = failure.Exception ?? string.Empty;

        if (exception.Length > 4000)
            exception = exception[..4000] + "\n...";

        var text = new StringBuilder()
            .AppendLine($"*Job:* {failure.JobDisplayName ?? failure.JobNameInWorker}")
            .AppendLine($"*Failed at:* {failure.FailedAt:yyyy-MM-dd HH:mm:ss} UTC")
            .AppendLine($"*Failure type:* {failure.FailureType}")
            .AppendLine($"*Retries:* {failure.RetryCount}")
            .AppendLine($"*Worker:* {failure.WorkerId}");

        if (link != null)
            text.AppendLine($"*In Milvaion:* {link}");

        if (exception.Length > 0)
            text.AppendLine().AppendLine("{noformat}").AppendLine(exception.Replace("{noformat}", "{ noformat}")).AppendLine("{noformat}");

        return text.ToString();
    }

    /// <summary>The address of an issue: <c>&lt;Jira address&gt;/browse/&lt;key&gt;</c>.</summary>
    public static string BrowseUrl(string baseUrl, string key)
        => string.IsNullOrWhiteSpace(baseUrl) ? null : $"{baseUrl.TrimEnd('/')}/browse/{Uri.EscapeDataString(key)}";

    private async Task<FailureIssue> OpenCoreAsync(IssueTrackerSetting setting, FailedOccurrence failure, CancellationToken cancellationToken)
    {
        var issue = await dbContext.FailureIssues.FirstOrDefaultAsync(i => i.FailedOccurrenceId == failure.Id, cancellationToken);

        if (issue is { State: FailureIssueState.Open or FailureIssueState.Closing or FailureIssueState.Closed })
            return issue;

        if (issue == null)
        {
            issue = new FailureIssue { Id = Guid.CreateVersion7(), ProjectId = failure.ProjectId, FailedOccurrenceId = failure.Id, JobId = failure.JobId };
            dbContext.FailureIssues.Add(issue);
        }

        issue.State = FailureIssueState.Opening;
        issue.LastError = null;

        var link = Link(failure.Id);

        var shared = await dbContext.FailureIssues.AsNoTracking()
                                                  .Where(i => i.JobId == failure.JobId && i.State == FailureIssueState.Open && i.IssueKey != null && i.FailedOccurrenceId != failure.Id)
                                                  .OrderByDescending(i => i.CreationDate)
                                                  .FirstOrDefaultAsync(cancellationToken);

        try
        {
            if (shared != null)
            {
                var comment = $"Failed again at {failure.FailedAt:yyyy-MM-dd HH:mm:ss} UTC: {Shorten(failure.Exception?.Split('\n', 2)[0].Trim(), 500)}{(link != null ? $"\n{link}" : null)}";

                await CallAsync(setting, "addComment", new JsonObject { ["issue"] = shared.IssueKey, ["body"] = comment }, cancellationToken);

                issue.IssueKey = shared.IssueKey;
                issue.IssueUrl = shared.IssueUrl;
            }
            else
            {
                var input = new JsonObject
                {
                    ["project"] = setting.JiraProject,
                    ["issueType"] = setting.IssueType,
                    ["summary"] = SummaryOf(failure),
                    ["description"] = DescriptionOf(failure, link),
                };

                var labels = (setting.Labels ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                                             .Select(l => l.Replace(' ', '-'))
                                                             .ToList();

                if (labels.Count > 0)
                    input["labels"] = new JsonArray([.. labels.Select(l => (JsonNode)l)]);

                var body = await CallAsync(setting, "createIssue", input, cancellationToken);
                var key = Text(body?["key"]) ?? throw new IssueTrackerException("Jira did not say the key of the new issue.");

                var connection = await dbContext.ConnectorConnections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == setting.ConnectionId, cancellationToken);

                issue.IssueKey = key;
                issue.IssueUrl = BrowseUrl(connection?.BaseUrl, key);
            }

            issue.State = FailureIssueState.Open;
        }
        catch (IssueTrackerException ex)
        {
            issue.State = FailureIssueState.Failed;
            issue.LastError = Shorten(ex.Message, 1000);
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        return issue;
    }

    private async Task CommentOnResolvedAsync(IssueTrackerSetting setting, string key, IReadOnlyCollection<Guid> resolvedNow, CancellationToken cancellationToken)
    {
        var issues = await dbContext.FailureIssues.Where(i => i.IssueKey == key && i.State == FailureIssueState.Open).ToListAsync(cancellationToken);
        var ids = issues.Select(i => i.FailedOccurrenceId).ToList();

        var failures = await dbContext.FailedOccurrences.AsNoTracking()
                                                        .Where(f => ids.Contains(f.Id))
                                                        .Select(f => new { f.Id, f.Resolved, f.ResolvedBy, f.ResolutionNote })
                                                        .ToListAsync(cancellationToken);

        var resolved = failures.Where(f => f.Resolved && resolvedNow.Contains(f.Id)).ToList();

        if (resolved.Count == 0)
            return;

        var open = failures.Count(f => !f.Resolved);
        var who = resolved.Select(f => f.ResolvedBy).FirstOrDefault(w => !string.IsNullOrEmpty(w)) ?? "someone";
        var notes = resolved.Select(f => f.ResolutionNote?.Trim()).Where(n => !string.IsNullOrEmpty(n)).Distinct().ToList();

        var comment = new StringBuilder(resolved.Count == 1 ? $"Resolved in Milvaion by {who}." : $"{resolved.Count} failures resolved in Milvaion by {who}.");

        foreach (var note in notes.Take(5))
            comment.Append('\n').Append(Shorten(note, 1000));

        if (open > 0)
            comment.Append($"\n{open} failure(s) on this issue are still unresolved.");

        try
        {
            await CallAsync(setting, "addComment", new JsonObject { ["issue"] = key, ["body"] = comment.ToString() }, cancellationToken);

            if (open == 0 && !string.IsNullOrEmpty(setting.CloseTransition))
            {
                await CallAsync(setting, "transitionIssue", new JsonObject { ["issue"] = key, ["transition"] = setting.CloseTransition }, cancellationToken);

                foreach (var issue in issues)
                    issue.State = FailureIssueState.Closed;
            }

            foreach (var issue in issues)
                issue.LastError = null;
        }
        catch (IssueTrackerException ex)
        {
            foreach (var issue in issues)
                issue.LastError = Shorten(ex.Message, 1000);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<IssueTrackerSetting> RequireSettingAsync(CancellationToken cancellationToken)
    {
        var setting = await dbContext.IssueTrackerSettings.AsNoTracking().FirstOrDefaultAsync(cancellationToken);

        return setting is { IsEnabled: true }
            ? setting
            : throw new IssueTrackerException("Jira issues are not set up for this project. Turn them on in Settings → Jira issues.");
    }

    private async Task<JsonNode> CallAsync(IssueTrackerSetting setting, string action, JsonObject input, CancellationToken cancellationToken)
    {
        try
        {
            return await connectorSource.CallAsync(setting.ProjectId, setting.ConnectionId, action, input, TimeoutSeconds, cancellationToken);
        }
        catch (EventTriggerException ex)
        {
            throw new IssueTrackerException($"Jira: {ex.Message}", ex);
        }
    }

    private async Task<string> ReadSecretAsync(int projectId, string name, CancellationToken cancellationToken)
    {
        var reference = $"{{{{secret:db:{name}}}}}";

        try
        {
            var value = await secretResolver.ResolveAsync(reference, projectId, cancellationToken);

            // With secrets turned off the reference comes back as it is. Values are JSON-escaped for job data.
            return value == reference ? null : JsonSerializer.Deserialize<string>($"\"{value}\"");
        }
        catch (Exception)
        {
            return null;
        }
    }

    private string Link(Guid failedOccurrenceId)
    {
        var app = alertingOptions.Value.MilvaionAppUrl;

        return string.IsNullOrWhiteSpace(app) ? null : $"{app.TrimEnd('/')}/failed-executions/{failedOccurrenceId}";
    }

    private IssueTrackerSettingDto ToDto(IssueTrackerSetting setting) => new()
    {
        IsEnabled = setting?.IsEnabled ?? false,
        ConnectionId = setting?.ConnectionId,
        JiraProject = setting?.JiraProject,
        IssueType = setting?.IssueType ?? "Bug",
        Labels = setting?.Labels ?? "milvaion",
        AutoOpen = setting?.AutoOpen ?? false,
        CloseTransition = setting?.CloseTransition,
        WebhookSecretName = setting?.WebhookSecretName,
        WebhookPath = $"/api/v1/issuetracker/jira/{projectContext.ProjectSlug}/hook",
    };

    private static void Check(string value, int max, string what)
    {
        if (value?.Length > max)
            throw new IssueTrackerException($"{what} is longer than {max} characters.");
    }

    private static string Blank(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Shorten(string value, int max) => value == null || value.Length <= max ? value : value[..(max - 3)] + "...";

    private static string Text(JsonNode node) => node is JsonValue value ? (value.TryGetValue<string>(out var text) ? text : value.ToJsonString()) : null;
}
