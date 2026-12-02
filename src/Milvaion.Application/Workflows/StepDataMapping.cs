using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Workflows;

/// <summary>
/// One data mapping of a step, stored as <c>"[stepId:]sourcePath": "targetPath"</c>.
/// </summary>
/// <param name="StepRef">The step to read from, or null to read from the parent steps.</param>
/// <param name="SourcePath">Path into the source step's result, or <c>*</c> for the whole result.</param>
/// <param name="TargetPath">Path in the job data to write to.</param>
public sealed record StepDataMapping(string StepRef, string SourcePath, string TargetPath)
{
    /// <summary>
    /// Source path that maps the whole result.
    /// </summary>
    public const string WholeResult = "*";

    // A JsonObject with a repeated property throws when it is first read. Treat such text as not being JSON.
    private static readonly JsonDocumentOptions _documentOptions = new() { AllowDuplicateProperties = false };

    /// <summary>
    /// Parses a step's data mappings.
    /// </summary>
    /// <exception cref="FormatException">The mappings are malformed.</exception>
    public static List<StepDataMapping> Parse(string dataMappings)
    {
        Dictionary<string, string> raw;

        try
        {
            raw = JsonSerializer.Deserialize<Dictionary<string, string>>(dataMappings);
        }
        catch (JsonException)
        {
            throw new FormatException("Data mappings must be a JSON object of \"source\": \"target\" strings.");
        }

        return [.. (raw ?? []).Select(m => ParseOne(m.Key, m.Value))];
    }

    private static StepDataMapping ParseOne(string source, string target)
    {
        var parts = source.Split(':', 2);
        var stepRef = parts.Length == 2 ? parts[0].Trim() : null;
        var path = parts[^1].Trim();

        if (stepRef == string.Empty || (path != WholeResult && !WorkflowJsonPath.IsValid(path)))
            throw new FormatException($"Data mapping '{source}' is not valid. Use \"stepId:path\", \"path\" or * for the whole result.");

        if (!WorkflowJsonPath.IsValid(target))
            throw new FormatException($"Data mapping '{source}' has no valid target path.");

        return new StepDataMapping(stepRef, path, target);
    }

    /// <summary>
    /// Writes the mapped values of the source steps into <paramref name="jobData"/>.
    /// </summary>
    /// <param name="jobData">Job data to write into.</param>
    /// <param name="dataMappings">The step's data mappings.</param>
    /// <param name="parentIds">Closest upstream task steps, in edge order; the source of a mapping without a step id.</param>
    /// <param name="stepOccurrences">The run's step occurrences.</param>
    /// <exception cref="FormatException">A mapping is malformed or its value cannot be read.</exception>
    public static string Apply(string jobData, string dataMappings, List<Guid> parentIds, Dictionary<Guid, JobOccurrence> stepOccurrences)
    {
        var mappings = Parse(dataMappings);

        if (mappings.Count == 0)
            return jobData;

        var target = ParseJobData(jobData);
        var before = target.ToJsonString();

        foreach (var mapping in mappings)
        {
            var label = mapping.StepRef == null ? mapping.SourcePath : $"{mapping.StepRef}:{mapping.SourcePath}";
            List<JobOccurrence> sources;

            if (mapping.StepRef == null)
            {
                sources = [.. parentIds.Where(stepOccurrences.ContainsKey).Select(id => stepOccurrences[id])];

                if (sources.Count == 0)
                    throw new FormatException($"Data mapping '{label}' has no parent step to read from.");
            }
            else
            {
                if (!Guid.TryParse(mapping.StepRef, out var stepId) || !stepOccurrences.TryGetValue(stepId, out var source))
                    throw new FormatException($"Data mapping '{label}' reads from a step that is not part of this run.");

                sources = [source];
            }

            // A branch that was not taken has nothing to map.
            sources.RemoveAll(o => o.StepStatus == WorkflowStepStatus.Skipped);

            if (sources.Count == 0)
                continue;

            var found = false;

            foreach (var source in sources.Where(o => !string.IsNullOrWhiteSpace(o.Result)))
            {
                if (!mapping.TryRead(source.Result, out var value))
                    continue;

                MappedSecretGuard.CheckValue(value, label);
                WorkflowJsonPath.SetValue(target, mapping.TargetPath, value?.DeepClone());
                found = true;
                break;
            }

            if (!found)
                throw new FormatException($"Data mapping '{label}' found no value in the result of the source step.");
        }

        var after = target.ToJsonString();

        MappedSecretGuard.CheckJobData(before, after);

        return after;
    }

    private bool TryRead(string result, out JsonNode value)
    {
        JsonNode json;

        try
        {
            json = JsonNode.Parse(result, documentOptions: _documentOptions);
        }
        catch (JsonException)
        {
            // A job may return plain text. It can only be mapped as a whole.
            value = SourcePath == WholeResult ? JsonValue.Create(result) : null;
            return SourcePath == WholeResult;
        }

        if (SourcePath == WholeResult)
        {
            value = json;
            return true;
        }

        return WorkflowJsonPath.TryGetValue(json, SourcePath, out value);
    }

    private static JsonObject ParseJobData(string jobData)
    {
        if (string.IsNullOrWhiteSpace(jobData))
            return [];

        try
        {
            return JsonNode.Parse(jobData, documentOptions: _documentOptions) switch
            {
                null => [],
                JsonObject obj => obj,
                _ => throw new FormatException("Data mappings need job data that is a JSON object."),
            };
        }
        catch (JsonException)
        {
            throw new FormatException("Data mappings need job data that is a JSON object.");
        }
    }
}
