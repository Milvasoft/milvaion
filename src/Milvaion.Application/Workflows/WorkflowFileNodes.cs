using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Workflows;

/// <summary>
/// What a file data node does, with its expressions evaluated when it starts.
/// </summary>
public sealed record WorkflowFileRequest
{
    /// <summary>read or write.</summary>
    public string Operation { get; init; }

    /// <summary>Read: a file ref (<c>milvaion://...</c>), or the content itself as text, such as the body an HTTP step returned.</summary>
    public string File { get; init; }

    /// <summary>auto (read only), csv, xlsx or json.</summary>
    public string Format { get; init; }

    /// <summary>Excel sheet: read, its name or its number from 1 (the first sheet when empty); write, the name of the sheet.</summary>
    public string Sheet { get; init; }

    /// <summary>Whether the first row (after the skipped ones) holds the column names.</summary>
    public bool HasHeader { get; init; } = true;

    /// <summary>CSV separator: a single character or <c>tab</c>. Read: found from the first line when empty; write: a comma.</summary>
    public string Delimiter { get; init; }

    /// <summary>Read: rows to skip before the header, such as a title above a table.</summary>
    public int SkipRows { get; init; }

    /// <summary>Read: the most rows returned.</summary>
    public int MaxRows { get; init; } = WorkflowFileNodes.DefaultMaxRows;

    /// <summary>Read: whether CSV numbers and true/false become numbers and booleans, and Excel cells keep their type.</summary>
    public bool InferTypes { get; init; } = true;

    /// <summary>Write: the rows, objects (one column per property) or arrays (one cell per item).</summary>
    public JsonNode Rows { get; init; }

    /// <summary>Write: the columns and their order; every property of the rows when empty.</summary>
    public List<string> Columns { get; init; }

    /// <summary>Write: the name of the file; <c>export.&lt;format&gt;</c> when empty.</summary>
    public string FileName { get; init; }
}

/// <summary>
/// The file data node: reads a CSV, Excel or JSON file into rows, or writes rows to such a file, inside the engine.
/// </summary>
/// <remarks>
/// <para>Config: <c>operation</c> (read or write). A read takes <c>file</c>, a file ref or the content itself as text, and
/// optionally <c>format</c> (auto, csv, xlsx, json), <c>sheet</c>, <c>hasHeader</c>, <c>delimiter</c>, <c>skipRows</c>,
/// <c>maxRows</c> and <c>inferTypes</c>. A write takes <c>rows</c> and optionally <c>format</c> (csv, xlsx, json),
/// <c>columns</c>, <c>fileName</c>, <c>sheet</c> and <c>delimiter</c>. Every text may hold expressions.</para>
/// <para>A read's result is <c>{ file, format, sheet, sheets, columns, rowCount, totalRows, truncated, rows }</c>, so a later
/// step reads <c>steps.k.result.rows</c>. A write's is <c>{ ref, name, size, format, contentType, rowCount, columns }</c>:
/// <c>steps.k.result.ref</c> is the file for an e-mail attachment or an upload. It leaves by <c>success</c>; a failure by
/// <c>error</c> when that port has an edge, otherwise it fails the run.</para>
/// <para>When the engine pass that ran the node cannot be saved the node runs again on the next pass, so a write may then
/// store a second copy of the file.</para>
/// </remarks>
public static class WorkflowFileNodes
{
    /// <summary>The operations.</summary>
    public static readonly string[] Operations = ["read", "write"];

    /// <summary>Formats a read accepts.</summary>
    public static readonly string[] ReadFormats = ["auto", "csv", "xlsx", "json"];

    /// <summary>Formats a write makes.</summary>
    public static readonly string[] WriteFormats = ["csv", "xlsx", "json"];

    /// <summary>Rows a read returns when maxRows is not set.</summary>
    public const int DefaultMaxRows = 1000;

    /// <summary>Most rows a read returns.</summary>
    public const int MaxReadRows = 10_000;

    /// <summary>Most rows a write takes.</summary>
    public const int MaxWriteRows = 100_000;

    /// <summary>Largest file a read opens.</summary>
    public const int MaxReadBytes = 20 * 1024 * 1024;

    /// <summary>
    /// Largest result of a read, so later steps can still read it: an expression result is at most 1 MiB.
    /// </summary>
    public const int MaxResultBytes = 900 * 1024;

    /// <summary>Most rows a read skips.</summary>
    public const int MaxSkipRows = 1_000_000;

    /// <summary>Longest name of an Excel sheet.</summary>
    public const int MaxSheetNameLength = 31;

    /// <summary>Most characters an Excel cell holds.</summary>
    public const int MaxExcelCellLength = 32_767;

    private static readonly char[] _sheetNameInvalid = ['/', '\\', ':', '[', ']', '?', '*'];

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// What is wrong with the name of the Excel sheet a write makes, or null when Excel takes it. An empty name is fine:
    /// the sheet is then Sheet1.
    /// </summary>
    public static string SheetNameProblem(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        name = name.Trim();

        if (name.Length > MaxSheetNameLength)
            return $"A sheet name is at most {MaxSheetNameLength} characters; '{name}' has {name.Length}.";

        if (name.IndexOfAny(_sheetNameInvalid) >= 0)
            return $"A sheet name cannot hold / \\ : [ ] ? or *; '{name}' does.";

        if (name.StartsWith('\'') || name.EndsWith('\''))
            return $"A sheet name cannot start or end with an apostrophe; '{name}' does.";

        return null;
    }

    /// <summary>
    /// Checks the configuration of a file data node.
    /// </summary>
    /// <exception cref="FormatException">It is not valid. The message says where.</exception>
    public static void Validate(JsonObject config)
    {
        var operation = ReadText(config?["operation"])?.Trim().ToLowerInvariant();

        if (!Operations.Contains(operation))
            throw new FormatException($"Config.operation: Use {string.Join(" or ", Operations)}.");

        var format = ReadText(config["format"]);

        if (operation == "read")
        {
            if (string.IsNullOrWhiteSpace(ReadText(config["file"])))
                throw new FormatException("Config.file: Name the file to read, a file ref such as {{ steps.download.result.ref }} or its content.");

            if (!IsTemplate(format) && format != null && !ReadFormats.Contains(format.Trim().ToLowerInvariant()))
                throw new FormatException($"Config.format: Use {string.Join(", ", ReadFormats)}.");

            CheckNumber(config["maxRows"], "Config.maxRows", 1, MaxReadRows);
            CheckNumber(config["skipRows"], "Config.skipRows", 0, MaxSkipRows);
        }
        else
        {
            if (config["rows"] is null || config["rows"] is JsonValue rows && rows.GetValueKind() == JsonValueKind.String && string.IsNullOrWhiteSpace(rows.GetValue<string>()))
                throw new FormatException("Config.rows: Name the rows to write, such as {{ steps.load.result.rows }}.");

            if (!IsTemplate(format) && format != null && !WriteFormats.Contains(format.Trim().ToLowerInvariant()))
                throw new FormatException($"Config.format: Use {string.Join(", ", WriteFormats)}.");

            if (config["columns"] is JsonNode columns && columns is not JsonArray && !(columns is JsonValue v && v.GetValueKind() == JsonValueKind.String))
                throw new FormatException("Config.columns: A list of column names.");

            if (ReadText(config["sheet"]) is { } sheet && !IsTemplate(sheet) && SheetNameProblem(sheet) is { } problem)
                throw new FormatException("Config.sheet: " + problem);
        }

        if (ReadText(config["delimiter"]) is { Length: > 0 } delimiter && !IsTemplate(delimiter) && ParseDelimiter(delimiter) == null)
            throw new FormatException("Config.delimiter: A single character, or tab.");

        WorkflowTemplates.Find(config, "Config");
    }

    /// <summary>
    /// The request of a node, with its expressions evaluated.
    /// </summary>
    /// <exception cref="FormatException">An expression cannot be evaluated or a value is out of range.</exception>
    public static WorkflowFileRequest CreateRequest(JsonObject config, WorkflowExpressionContext context, DateTimeOffset now)
    {
        var evaluated = WorkflowTemplates.Evaluate(config ?? [], "Config", context, now) as JsonObject ?? [];
        var operation = ReadText(evaluated["operation"])?.Trim().ToLowerInvariant();

        if (!Operations.Contains(operation))
            throw new FormatException($"Config.operation: Use {string.Join(" or ", Operations)}.");

        var format = ReadText(evaluated["format"])?.Trim().ToLowerInvariant();

        if (string.IsNullOrEmpty(format))
            format = operation == "read" ? "auto" : null;

        if (format != null && !(operation == "read" ? ReadFormats : WriteFormats).Contains(format))
            throw new FormatException($"Config.format: '{format}' is not a format to {operation}.");

        var rows = evaluated["rows"]?.DeepClone();

        // Rows written as JSON text (a value pasted in, or a step that returned text) are read as JSON.
        if (rows is JsonValue text && text.GetValueKind() == JsonValueKind.String)
        {
            try
            {
                rows = JsonNode.Parse(text.GetValue<string>());
            }
            catch (JsonException)
            {
                throw new FormatException("Config.rows: The rows are text that is not JSON. Give a list of objects or of lists.");
            }
        }

        if (operation == "write" && rows is not JsonArray)
            throw new FormatException("Config.rows: The rows must be a list, such as {{ steps.load.result.rows }}.");

        // Ranges are checked before the numbers become ints, so 1e20 is refused by name instead of overflowing.
        var maxRowsValue = ReadDecimal(evaluated["maxRows"], "Config.maxRows") ?? DefaultMaxRows;
        var skipRowsValue = ReadDecimal(evaluated["skipRows"], "Config.skipRows") ?? 0;

        if (maxRowsValue < 1 || maxRowsValue > MaxReadRows)
            throw new FormatException($"Config.maxRows: Use a number from 1 to {MaxReadRows}.");

        if (skipRowsValue < 0 || skipRowsValue > MaxSkipRows)
            throw new FormatException($"Config.skipRows: Use a number from 0 to {MaxSkipRows}.");

        var maxRows = (int)decimal.Truncate(maxRowsValue);
        var skipRows = (int)decimal.Truncate(skipRowsValue);

        var delimiter = ReadScalar(evaluated["delimiter"]);

        if (!string.IsNullOrEmpty(delimiter) && ParseDelimiter(delimiter) == null)
            throw new FormatException("Config.delimiter: A single character, or tab.");

        return new WorkflowFileRequest
        {
            Operation = operation,
            File = ReadFileValue(evaluated["file"]),
            Format = format,
            Sheet = ReadScalar(evaluated["sheet"]),
            HasHeader = evaluated["hasHeader"] is not JsonValue header || header.GetValueKind() != JsonValueKind.False,
            Delimiter = delimiter,
            SkipRows = skipRows,
            MaxRows = maxRows,
            InferTypes = evaluated["inferTypes"] is not JsonValue infer || infer.GetValueKind() != JsonValueKind.False,
            Rows = rows,
            Columns = ReadColumns(evaluated["columns"]),
            FileName = ReadScalar(evaluated["fileName"])?.Trim(),
        };
    }

    /// <summary>The request as stored with the step run.</summary>
    public static string Serialize(WorkflowFileRequest request) => JsonSerializer.Serialize(request, _json);

    /// <summary>A stored request; null when the text is not one.</summary>
    public static WorkflowFileRequest Read(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonSerializer.Deserialize<WorkflowFileRequest>(json, _json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The separator a delimiter setting names: one character, or <c>tab</c> / <c>\t</c>; null when it is neither.</summary>
    public static char? ParseDelimiter(string delimiter) => delimiter switch
    {
        null or "" => null,
        "\t" or "\\t" => '\t',
        _ when delimiter.Equals("tab", StringComparison.OrdinalIgnoreCase) => '\t',
        _ when delimiter.Length == 1 && delimiter[0] is not ('"' or '\r' or '\n') => delimiter[0],
        _ => null,
    };

    /// <summary>A completed outcome with a result.</summary>
    public static WorkflowNodeOutcome Completed(DateTime at, JsonObject result)
        => new(WorkflowStepStatus.Completed, WorkflowRunPlanner.SuccessPort, at, Result: result.ToJsonString());

    /// <summary>A failed outcome.</summary>
    public static WorkflowNodeOutcome Failed(DateTime at, string error) => new(WorkflowStepStatus.Failed, At: at, Error: error);

    // The file is usually a ref; a step result that is an object with a ref (an upload's result) is read for its ref.
    private static string ReadFileValue(JsonNode node) => node switch
    {
        JsonValue value when value.GetValueKind() == JsonValueKind.String => value.GetValue<string>(),
        JsonObject file when file["ref"] is JsonValue reference && reference.GetValueKind() == JsonValueKind.String => reference.GetValue<string>(),
        null => null,
        _ => node.ToJsonString(),
    };

    private static List<string> ReadColumns(JsonNode node)
    {
        var names = node switch
        {
            JsonArray array => array.Select(ReadScalar),
            JsonValue value when value.GetValueKind() == JsonValueKind.String => value.GetValue<string>().Split(',', StringSplitOptions.TrimEntries),
            _ => [],
        };

        var columns = names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct().ToList();

        return columns.Count == 0 ? null : columns;
    }

    private static bool IsTemplate(string text) => text?.Contains("{{", StringComparison.Ordinal) == true;

    private static string ReadText(JsonNode node) => node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    private static string ReadScalar(JsonNode node) => node is JsonValue value
        ? value.GetValueKind() switch
        {
            JsonValueKind.String => value.GetValue<string>(),
            JsonValueKind.Number => value.ToJsonString(),
            _ => null,
        }
        : null;

    private static decimal? ReadDecimal(JsonNode node, string path)
    {
        if (node == null || node.GetValueKind() == JsonValueKind.Null)
            return null;

        var text = node.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : node.ToJsonString();

        if (string.IsNullOrWhiteSpace(text))
            return null;

        return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number
            : throw new FormatException($"{path}: '{text}' is not a number.");
    }

    private static void CheckNumber(JsonNode node, string path, decimal min, decimal max)
    {
        if (node == null || node.GetValueKind() is JsonValueKind.Null || node.GetValueKind() == JsonValueKind.String && IsTemplate(node.GetValue<string>()))
            return;

        var number = ReadDecimal(node, path);

        if (number < min || number > max)
            throw new FormatException($"{path}: Use a number between {min.ToString(CultureInfo.InvariantCulture)} and {max.ToString(CultureInfo.InvariantCulture)}.");
    }
}
