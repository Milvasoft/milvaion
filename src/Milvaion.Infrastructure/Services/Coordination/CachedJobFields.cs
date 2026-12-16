using Milvaion.Application.Utils.Scheduling;
using System.Globalization;

namespace Milvaion.Infrastructure.Services.Coordination;

/// <summary>
/// Field names and formats of a cached job, shared by every coordination store.
/// </summary>
internal static class CachedJobFields
{
    /// <summary>
    /// Formats a job as field values.
    /// </summary>
    public static Dictionary<string, string> ToFields(ScheduledJob job) => new()
    {
        ["Id"] = job.Id.ToString(),
        ["ProjectId"] = job.ProjectId.ToString(CultureInfo.InvariantCulture),
        ["DisplayName"] = job.DisplayName ?? string.Empty,
        ["Description"] = job.Description ?? string.Empty,
        ["Tags"] = job.Tags ?? string.Empty,
        ["JobType"] = job.JobNameInWorker ?? string.Empty,
        ["JobData"] = job.JobData ?? string.Empty,
        ["CronExpression"] = job.CronExpression ?? string.Empty,
        ["TimeZoneId"] = job.TimeZoneId ?? string.Empty,
        ["MissedRunPolicy"] = ((int)job.MissedRunPolicy).ToString(),
        ["MaxCatchUpRuns"] = job.MaxCatchUpRuns.ToString(),
        ["Priority"] = job.Priority.ToString(),
        ["ExclusionCalendarIds"] = FormatGuidList(job.ExclusionCalendarIds),
        ["IsActive"] = job.IsActive.ToString(),
        ["ConcurrentExecutionPolicy"] = ((int)job.ConcurrentExecutionPolicy).ToString(),
        ["WorkerId"] = job.WorkerId ?? string.Empty,
        ["RoutingPattern"] = job.RoutingPattern ?? string.Empty,
        ["ZombieTimeoutMinutes"] = job.ZombieTimeoutMinutes?.ToString() ?? string.Empty,
        ["ExecutionTimeoutSeconds"] = job.ExecutionTimeoutSeconds?.ToString() ?? string.Empty,
        ["Version"] = job.Version.ToString(),
        ["CreationDate"] = job.CreationDate?.ToString("O") ?? string.Empty,
        ["CreatorUserName"] = job.CreatorUserName ?? string.Empty,
        ["ExecuteAt"] = job.ExecuteAt.ToString("O"),
        ["IsExternal"] = job.IsExternal.ToString(),
        ["ExternalJobId"] = job.ExternalJobId ?? string.Empty,
        ["ConcurrencyKey"] = job.ConcurrencyKey ?? string.Empty,
        ["MaxConcurrentRuns"] = job.MaxConcurrentRuns?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
        ["ConcurrencyGroup"] = job.ConcurrencyGroup ?? string.Empty,
        ["RateLimits"] = job.RateLimits is { Count: > 0 } ? System.Text.Json.JsonSerializer.Serialize(job.RateLimits) : string.Empty,
    };

    /// <summary>
    /// Reads a job back from its fields.
    /// </summary>
    public static ScheduledJob FromFields(Dictionary<string, string> dict)
    {
        return new ScheduledJob
        {
            Id = Guid.Parse(dict["Id"]),
            // Entries cached before projects existed belong to the Default project, like every row of that time.
            ProjectId = dict.TryGetValue("ProjectId", out var projectIdStr) && int.TryParse(projectIdStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var projectId) && projectId > 0
                ? projectId
                : ProjectDefaults.DefaultProjectId,
            DisplayName = dict.GetValueOrDefault("DisplayName"),
            Description = dict.GetValueOrDefault("Description"),
            Tags = dict.GetValueOrDefault("Tags"),
            JobNameInWorker = dict["JobType"],
            JobData = dict.GetValueOrDefault("JobData"),
            CronExpression = string.IsNullOrEmpty(dict.GetValueOrDefault("CronExpression")) ? null : dict["CronExpression"],
            IsActive = bool.Parse(dict["IsActive"]),
            ConcurrentExecutionPolicy = dict.TryGetValue("ConcurrentExecutionPolicy", out var policyStr) && int.TryParse(policyStr, out var policyInt)
                ? (ConcurrentExecutionPolicy)policyInt
                : ConcurrentExecutionPolicy.Skip,
            WorkerId = string.IsNullOrEmpty(dict.GetValueOrDefault("WorkerId")) ? null : dict["WorkerId"],
            RoutingPattern = string.IsNullOrEmpty(dict.GetValueOrDefault("RoutingPattern")) ? null : dict["RoutingPattern"],
            ZombieTimeoutMinutes = dict.TryGetValue("ZombieTimeoutMinutes", out var timeoutStr) && int.TryParse(timeoutStr, out var timeout) ? timeout : null,
            ExecutionTimeoutSeconds = dict.TryGetValue("ExecutionTimeoutSeconds", out var execTimeoutStr) && int.TryParse(execTimeoutStr, out var execTimeout) ? execTimeout : null,
            Version = dict.TryGetValue("Version", out var versionStr) && int.TryParse(versionStr, out var version) ? version : 1,
            CreationDate = string.IsNullOrEmpty(dict.GetValueOrDefault("CreationDate")) ? null : DateTime.Parse(dict["CreationDate"], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            CreatorUserName = string.IsNullOrEmpty(dict.GetValueOrDefault("CreatorUserName")) ? null : dict["CreatorUserName"],
            ExecuteAt = dict.TryGetValue("ExecuteAt", out var executeAtStr) && DateTime.TryParse(executeAtStr, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var executeAt) ? executeAt : DateTime.MinValue,
            IsExternal = dict.TryGetValue("IsExternal", out var isExternalStr) && bool.TryParse(isExternalStr, out var isExternal) && isExternal,
            ExternalJobId = dict.GetValueOrDefault("ExternalJobId"),
            // Entries cached before these fields existed fall back to the column defaults, which are exactly the old behaviour.
            TimeZoneId = string.IsNullOrEmpty(dict.GetValueOrDefault("TimeZoneId")) ? ScheduledJob.DefaultTimeZoneId : dict["TimeZoneId"],
            MissedRunPolicy = dict.TryGetValue("MissedRunPolicy", out var missedStr) && int.TryParse(missedStr, out var missed) ? (MissedRunPolicy)missed : MissedRunPolicy.RunOnce,
            MaxCatchUpRuns = dict.TryGetValue("MaxCatchUpRuns", out var maxCatchUpStr) && int.TryParse(maxCatchUpStr, out var maxCatchUp) ? maxCatchUp : ScheduledJob.DefaultMaxCatchUpRuns,
            Priority = dict.TryGetValue("Priority", out var priorityStr) && int.TryParse(priorityStr, out var priority) ? priority : 0,
            ExclusionCalendarIds = ParseGuidList(dict.GetValueOrDefault("ExclusionCalendarIds")),
            ConcurrencyKey = string.IsNullOrEmpty(dict.GetValueOrDefault("ConcurrencyKey")) ? null : dict["ConcurrencyKey"],
            MaxConcurrentRuns = dict.TryGetValue("MaxConcurrentRuns", out var maxRunsStr) && int.TryParse(maxRunsStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var maxRuns) ? maxRuns : null,
            ConcurrencyGroup = string.IsNullOrEmpty(dict.GetValueOrDefault("ConcurrencyGroup")) ? null : dict["ConcurrencyGroup"],
            RateLimits = ParseRateLimits(dict.GetValueOrDefault("RateLimits")),
        };
    }

    private static List<RateLimitUse> ParseRateLimits(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return [];

        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<RateLimitUse>>(value) ?? [];
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// Formats a list of ids for a hash field: comma separated, empty for none.
    /// </summary>
    public static string FormatGuidList(IEnumerable<Guid> ids) => ids is null ? string.Empty : string.Join(',', ids);

    /// <summary>
    /// Parses a hash field written by <see cref="FormatGuidList"/>, ignoring anything that is not an id.
    /// </summary>
    public static List<Guid> ParseGuidList(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return [];

        return [.. value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(v => Guid.TryParse(v, out var id) ? id : Guid.Empty)
                        .Where(id => id != Guid.Empty)];
    }
}
