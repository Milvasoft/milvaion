using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;

namespace Milvaion.Application.Importing;

/// <summary>
/// Helpers for the event triggers importers make: secrets by name, durations, file patterns, and checking the settings.
/// </summary>
public static partial class ImportTriggers
{
    /// <summary>
    /// Host put in settings whose host the export does not have (it was in a credential). It never resolves.
    /// </summary>
    public const string PlaceholderHost = "change-me.invalid";

    /// <summary>
    /// The secret name in a text that is exactly one secret reference; null otherwise.
    /// </summary>
    public static string SecretName(string reference)
    {
        var match = ExactReference().Match(reference?.Trim() ?? string.Empty);

        return match.Success ? match.Groups["name"].Value : null;
    }

    /// <summary>
    /// The name of a secret that holds a credential: a reference already made (a Kestra <c>secret('X')</c> that was
    /// translated), or a new secret the value goes into. Null for no value.
    /// </summary>
    public static string Secret(ImportSecrets secrets, string value, string foundIn, string itemKey, params string[] nameParts)
    {
        if (string.IsNullOrEmpty(value))
            return null;

        if (SecretName(value) is { } name)
        {
            secrets.Use(value, itemKey);
            return name;
        }

        return SecretName(secrets.Replace(value, foundIn, itemKey, nameParts));
    }

    /// <summary>
    /// Seconds of an ISO-8601 duration (<c>PT30S</c>) or a Go duration (<c>30s</c>); null when it is neither.
    /// </summary>
    public static int? Seconds(string duration)
    {
        if (string.IsNullOrWhiteSpace(duration))
            return null;

        try
        {
            return (int)Math.Min(int.MaxValue, XmlConvert.ToTimeSpan(duration.Trim()).TotalSeconds);
        }
        catch (FormatException)
        {
            return CronConversion.TryParseGoDuration(duration.Trim(), out var span) ? (int)Math.Min(int.MaxValue, span.TotalSeconds) : null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>
    /// An interval kept in the range triggers allow.
    /// </summary>
    public static int Interval(int? seconds, int fallback = 60) => Math.Clamp(seconds ?? fallback, EventTriggerConfig.MinIntervalSeconds, EventTriggerConfig.MaxIntervalSeconds);

    /// <summary>
    /// A file name pattern for a regular expression of the paths to match, when one can be made: <c>.*\.csv</c> becomes
    /// <c>*.csv</c>. The expression is matched against the path below the directory, so a leading <c>.*/</c> is dropped.
    /// </summary>
    /// <returns>The pattern, or null when the expression has more than <c>.*</c>, <c>.</c> and literals.</returns>
    public static string GlobOf(string regex)
    {
        if (string.IsNullOrWhiteSpace(regex))
            return "*";

        var text = regex.Trim();

        if (text.StartsWith('^'))
            text = text[1..];

        if (text.EndsWith('$') && !text.EndsWith("\\$", StringComparison.Ordinal))
            text = text[..^1];

        while (text.StartsWith(".*/", StringComparison.Ordinal))
            text = text[3..];

        var glob = new StringBuilder();

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];

            if (c == '.' && i + 1 < text.Length && text[i + 1] == '*')
            {
                glob.Append('*');
                i++;
            }
            else if (c == '.' && i + 1 < text.Length && text[i + 1] == '+')
            {
                glob.Append("?*");
                i++;
            }
            else if (c == '.')
            {
                glob.Append('?');
            }
            else if (c == '\\' && i + 1 < text.Length && !char.IsAsciiLetterOrDigit(text[i + 1]))
            {
                var literal = text[++i];

                if (literal is '*' or '?' or '[' or ']' or '{' or '}')
                    return null;

                glob.Append(literal);
            }
            else if ("\\()[]{}|+?*^$".Contains(c))
            {
                return null;
            }
            else
            {
                glob.Append(c);
            }
        }

        var pattern = glob.Length == 0 ? "*" : glob.ToString();

        return GlobPattern.TryCreate(pattern, out _) ? pattern : null;
    }

    /// <summary>
    /// Checks the settings as apply will. A flow trigger's source and a polling trigger's job are only known on apply,
    /// so they are filled with a stand-in here.
    /// </summary>
    /// <returns>What is wrong with them; empty when they are good.</returns>
    public static List<string> Check(ImportTriggerSpec trigger)
    {
        if (trigger.Kind == WorkflowTriggerKind.Webhook)
            return [];

        var config = (JsonObject)trigger.Config?.DeepClone() ?? [];

        if (trigger.Kind == WorkflowTriggerKind.Flow && trigger.SourceWorkflowRef != null)
            config["sourceId"] = Guid.NewGuid().ToString();

        if (trigger.Kind == WorkflowTriggerKind.Polling && trigger.JobRef != null)
            config["jobId"] = Guid.NewGuid().ToString();

        EventTriggerConfig.Parse(trigger.Kind, config, out var errors);

        return errors;
    }

    /// <summary>
    /// The settings with the ids apply knows, checked.
    /// </summary>
    /// <param name="trigger">The trigger.</param>
    /// <param name="sourceId">Id of the workflow a flow trigger watches.</param>
    /// <param name="jobId">Id of the job a polling trigger runs.</param>
    /// <param name="errors">What is wrong with them.</param>
    public static EventTriggerConfig Resolve(ImportTriggerSpec trigger, Guid? sourceId, Guid? jobId, out List<string> errors)
    {
        var config = (JsonObject)trigger.Config?.DeepClone() ?? [];

        if (sourceId is Guid source)
            config["sourceId"] = source.ToString();

        if (jobId is Guid job)
            config["jobId"] = job.ToString();

        return EventTriggerConfig.Parse(trigger.Kind, config, out errors);
    }

    /// <summary>
    /// What the triggers are, for the summary of a plan item: <c>, 1 webhook trigger(s), 2 event trigger(s)</c>.
    /// </summary>
    public static string Summary(List<ImportTriggerSpec> triggers)
    {
        var webhooks = triggers.Count(t => t.Kind == WorkflowTriggerKind.Webhook);
        var events = triggers.Count - webhooks;

        return (webhooks > 0 ? $", {webhooks} webhook trigger(s)" : string.Empty) + (events > 0 ? $", {events} event trigger(s)" : string.Empty);
    }

    [GeneratedRegex(@"^\{\{secret:(?<name>[a-z0-9][a-z0-9._\-]*)\}\}$")]
    private static partial Regex ExactReference();
}
