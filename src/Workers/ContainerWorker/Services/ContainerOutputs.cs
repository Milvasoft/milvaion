using System.Text.Json;

namespace ContainerWorker.Services;

/// <summary>
/// What happened to an output line or an outputs file.
/// </summary>
public enum OutputCaptureStatus
{
    /// <summary>
    /// The line is ordinary output.
    /// </summary>
    NotOutput,

    /// <summary>
    /// Outputs were taken from it.
    /// </summary>
    Captured,

    /// <summary>
    /// It was meant as outputs but is not a JSON object.
    /// </summary>
    Invalid,

    /// <summary>
    /// Taking it would pass the size limit, so it was dropped.
    /// </summary>
    TooLarge
}

/// <summary>
/// Outcome of offering a line or file to <see cref="ContainerOutputs"/>.
/// </summary>
public sealed record OutputCapture(OutputCaptureStatus Status, IReadOnlyList<string> Keys, string Error)
{
    /// <summary>
    /// The line is ordinary output.
    /// </summary>
    public static readonly OutputCapture NotOutput = new(OutputCaptureStatus.NotOutput, [], null);
}

/// <summary>
/// Collects the outputs a container returns. A container returns outputs in either of two ways:
/// <list type="bullet">
/// <item>a line <c>::milvaion-output::{"key": value, ...}</c> on standard output (Kestra's <c>::{"outputs":{...}}::</c> is also understood);</item>
/// <item>a JSON object written to the outputs file named in the job data.</item>
/// </list>
/// Keys are merged in the order they arrive; a later value for a key replaces the earlier one.
/// </summary>
public sealed class ContainerOutputs(int maxBytes)
{
    /// <summary>
    /// Prefix of an output line.
    /// </summary>
    public const string LinePrefix = "::milvaion-output::";

    private const string _kestraPrefix = "::{";
    private const string _kestraSuffix = "}::";
    private const int _maxKeyLength = 200;

    private readonly Dictionary<string, JsonElement> _values = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _sizes = new(StringComparer.Ordinal);
    private long _bytes;

    /// <summary>
    /// The outputs collected so far.
    /// </summary>
    public IReadOnlyDictionary<string, JsonElement> Values => _values;

    /// <summary>
    /// Copies the outputs into a new dictionary.
    /// </summary>
    public Dictionary<string, JsonElement> ToDictionary() => new(_values, StringComparer.Ordinal);

    /// <summary>
    /// Whether <paramref name="line"/> is meant as an output line, valid or not.
    /// </summary>
    public static bool IsOutputLine(string line)
    {
        if (string.IsNullOrEmpty(line))
            return false;

        var trimmed = line.Trim();

        return trimmed.StartsWith(LinePrefix, StringComparison.Ordinal) || IsKestraLine(trimmed);
    }

    /// <summary>
    /// Takes the outputs of <paramref name="line"/> if it is an output line.
    /// </summary>
    public OutputCapture TryCaptureLine(string line)
    {
        if (string.IsNullOrEmpty(line))
            return OutputCapture.NotOutput;

        var trimmed = line.Trim();

        if (trimmed.StartsWith(LinePrefix, StringComparison.Ordinal))
            return Merge(trimmed[LinePrefix.Length..], kestraEnvelope: false);

        if (IsKestraLine(trimmed))
            return Merge(trimmed[2..^2], kestraEnvelope: true);

        return OutputCapture.NotOutput;
    }

    /// <summary>
    /// Takes the outputs of an outputs file, which must hold one JSON object. Empty content is ignored.
    /// </summary>
    public OutputCapture CaptureFile(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return new OutputCapture(OutputCaptureStatus.Captured, [], null);

        return Merge(content, kestraEnvelope: false);
    }

    private static bool IsKestraLine(string trimmed) => trimmed.Length > 5
                                                        && trimmed.StartsWith(_kestraPrefix, StringComparison.Ordinal)
                                                        && trimmed.EndsWith(_kestraSuffix, StringComparison.Ordinal)
                                                        && trimmed.Contains("\"outputs\"", StringComparison.Ordinal);

    private OutputCapture Merge(string json, bool kestraEnvelope)
    {
        JsonDocument document;

        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            return new OutputCapture(OutputCaptureStatus.Invalid, [], $"Outputs are not valid JSON: {ex.Message}");
        }

        using (document)
        {
            var root = document.RootElement;

            if (kestraEnvelope)
            {
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("outputs", out root))
                    return OutputCapture.NotOutput;
            }

            if (root.ValueKind != JsonValueKind.Object)
                return new OutputCapture(OutputCaptureStatus.Invalid, [], $"Outputs must be a JSON object, not {root.ValueKind}.");

            var incoming = new List<(string Key, JsonElement Value, int Size)>();

            foreach (var property in root.EnumerateObject())
            {
                if (property.Name.Length == 0 || property.Name.Length > _maxKeyLength)
                    return new OutputCapture(OutputCaptureStatus.Invalid, [], $"Output keys must be 1 to {_maxKeyLength} characters long.");

                var size = property.Name.Length + property.Value.GetRawText().Length;
                incoming.Add((property.Name, property.Value.Clone(), size));
            }

            // The size after the merge: replaced keys give back their old size.
            var after = _bytes;

            foreach (var group in incoming.GroupBy(i => i.Key, StringComparer.Ordinal))
            {
                var last = group.Last();
                after += last.Size - (_sizes.TryGetValue(last.Key, out var old) ? old : 0);
            }

            if (maxBytes > 0 && after > maxBytes)
                return new OutputCapture(OutputCaptureStatus.TooLarge, [.. incoming.Select(i => i.Key).Distinct()], $"Outputs would take {after} bytes, more than the limit of {maxBytes}.");

            foreach (var (key, value, size) in incoming)
            {
                _values[key] = value;
                _sizes[key] = size;
            }

            _bytes = after;

            return new OutputCapture(OutputCaptureStatus.Captured, [.. incoming.Select(i => i.Key).Distinct()], null);
        }
    }
}
