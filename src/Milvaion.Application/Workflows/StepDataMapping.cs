using System.Text.Json;

namespace Milvaion.Application.Workflows;

/// <summary>
/// One data mapping of a version 1 step, stored as <c>"[stepId:]sourcePath": "targetPath"</c>.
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
}
