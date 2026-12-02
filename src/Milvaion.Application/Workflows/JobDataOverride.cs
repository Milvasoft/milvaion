using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Workflows;

/// <summary>
/// A JSON object merged over a job's data: a step's job data override, or the job data sent for a step when the run was
/// triggered.
/// </summary>
public static class JobDataOverride
{
    private static readonly JsonDocumentOptions _documentOptions = new() { AllowDuplicateProperties = false };

    /// <summary>
    /// Whether the override is empty or a JSON object.
    /// </summary>
    public static bool IsValid(string jobDataOverride) => string.IsNullOrWhiteSpace(jobDataOverride) || Parse(jobDataOverride) is JsonObject;

    /// <summary>
    /// Merges <paramref name="jobDataOverride"/> on top of <paramref name="jobData"/>. Its top-level properties replace
    /// those of the job data. An empty override returns the job data as it is.
    /// </summary>
    /// <param name="jobData">Job data.</param>
    /// <param name="jobDataOverride">The override.</param>
    /// <param name="name">What the override is called in the message.</param>
    /// <exception cref="FormatException">The override or the job data is not a JSON object. The message does not hold the data.</exception>
    public static string Merge(string jobData, string jobDataOverride, string name = "job data override")
    {
        if (string.IsNullOrWhiteSpace(jobDataOverride))
            return jobData;

        if (Parse(jobDataOverride) is not JsonObject overlay)
            throw new FormatException($"The {name} is not a JSON object.");

        // Saving an override that was left blank stores "{}". It changes nothing, whatever the job data is.
        if (overlay.Count == 0)
            return jobData;

        var target = string.IsNullOrWhiteSpace(jobData) ? [] : Parse(jobData) as JsonObject ?? throw new FormatException($"The {name} cannot be applied: the job data is not a JSON object.");

        foreach (var property in overlay)
            target[property.Key] = property.Value?.DeepClone();

        return target.ToJsonString();
    }

    private static JsonNode Parse(string json)
    {
        try
        {
            return JsonNode.Parse(json, documentOptions: _documentOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
