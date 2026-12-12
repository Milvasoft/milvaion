using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Workflows;

/// <summary>
/// What a knowledge node does, with its expressions evaluated when it starts.
/// </summary>
public sealed record WorkflowKnowledgeRequest
{
    /// <summary>add, search or delete.</summary>
    public string Operation { get; init; }

    /// <summary>Name or id of the knowledge base.</summary>
    public string KnowledgeBase { get; init; }

    /// <summary>Name of the document an add stores or a delete removes.</summary>
    public string DocumentName { get; init; }

    /// <summary>The text an add stores.</summary>
    public string Text { get; init; }

    /// <summary>The file an add reads its text from, instead of <see cref="Text"/>.</summary>
    public string File { get; init; }

    /// <summary>Whether an add removes the documents with the same name once the new one is stored.</summary>
    public bool Replace { get; init; } = true;

    /// <summary>What a search looks for.</summary>
    public string Query { get; init; }

    /// <summary>How many chunks a search returns at most.</summary>
    public int TopK { get; init; } = 5;

    /// <summary>Lowest similarity, 0 to 1, of a chunk a search returns.</summary>
    public double MinScore { get; init; }

    /// <summary>The workflow, for usage records.</summary>
    public Guid? WorkflowId { get; init; }
}

/// <summary>
/// The knowledge node: adds a document to a knowledge base, searches one by meaning, or removes documents. It runs in the
/// API, outside the engine pass, since it calls the embedding model.
/// </summary>
/// <remarks>
/// <para>Config: <c>operation</c> (add, search or delete) and <c>knowledgeBase</c>. An add takes <c>documentName</c> and
/// <c>text</c> or <c>file</c> (a milvaion:// ref) and <c>replace</c> (default true); a search <c>query</c>, <c>topK</c>
/// (1 to 50, default 5) and <c>minScore</c> (0 to 1); a delete <c>documentName</c>. Every text may hold expressions.</para>
/// <para>Results: an add <c>{ documentId, documentName, chunks, characters }</c>, once the document is searchable; a
/// search <c>{ query, results: [{ documentName, chunkIndex, text, score }], context }</c>, where <c>context</c> is the
/// texts of the results one after another, ready for a prompt; a delete <c>{ deleted }</c>.</para>
/// </remarks>
public static class WorkflowKnowledgeNodes
{
    /// <summary>The operations.</summary>
    public static readonly string[] Operations = ["add", "search", "delete"];

    /// <summary>Most chunks a search returns.</summary>
    public const int MaxTopK = 50;

    /// <summary>Most characters of text an add stores.</summary>
    public const int MaxTextLength = 5_000_000;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Checks the configuration of a knowledge node.
    /// </summary>
    /// <exception cref="FormatException">It is not valid. The message says where.</exception>
    public static void Validate(JsonObject config)
    {
        var operation = ReadText(config?["operation"])?.Trim().ToLowerInvariant();

        if (!Operations.Contains(operation))
            throw new FormatException($"Config.operation: Use {string.Join(", ", Operations)}.");

        if (string.IsNullOrWhiteSpace(ReadText(config["knowledgeBase"])))
            throw new FormatException("Config.knowledgeBase: Choose a knowledge base.");

        switch (operation)
        {
            case "add":
                if (string.IsNullOrWhiteSpace(ReadText(config["documentName"])))
                    throw new FormatException("Config.documentName: Name the document.");

                if (string.IsNullOrWhiteSpace(ReadText(config["text"])) && string.IsNullOrWhiteSpace(ReadText(config["file"])))
                    throw new FormatException("Config.text: Give the text, or a file to read it from.");

                break;

            case "search":
                if (string.IsNullOrWhiteSpace(ReadText(config["query"])))
                    throw new FormatException("Config.query: Give what to search for.");

                CheckNumber(config["topK"], "Config.topK", 1, MaxTopK, wholeNumber: true);
                CheckNumber(config["minScore"], "Config.minScore", 0, 1, wholeNumber: false);
                break;

            case "delete":
                if (string.IsNullOrWhiteSpace(ReadText(config["documentName"])))
                    throw new FormatException("Config.documentName: Name the document to remove.");

                break;
        }

        WorkflowTemplates.Find(config, "Config");
    }

    /// <summary>
    /// The request of a node, with its expressions evaluated.
    /// </summary>
    /// <exception cref="FormatException">An expression cannot be evaluated or a value is out of range.</exception>
    public static WorkflowKnowledgeRequest CreateRequest(JsonObject config, WorkflowExpressionContext context, DateTimeOffset now, Guid? workflowId)
    {
        var evaluated = WorkflowTemplates.Evaluate(config ?? [], "Config", context, now) as JsonObject ?? [];

        var request = new WorkflowKnowledgeRequest
        {
            Operation = ReadText(evaluated["operation"])?.Trim().ToLowerInvariant(),
            KnowledgeBase = ReadScalar(evaluated["knowledgeBase"])?.Trim(),
            DocumentName = ReadScalar(evaluated["documentName"])?.Trim(),
            Text = ReadContent(evaluated["text"]),
            File = ReadScalar(evaluated["file"])?.Trim(),
            Replace = evaluated["replace"] is not JsonValue replace || replace.GetValueKind() != JsonValueKind.False,
            Query = ReadContent(evaluated["query"]),
            TopK = ReadWholeNumber(evaluated["topK"], "Config.topK", 1, MaxTopK) ?? 5,
            MinScore = (double)(ReadNumber(evaluated["minScore"], "Config.minScore") ?? 0),
            WorkflowId = workflowId,
        };

        if (!Operations.Contains(request.Operation))
            throw new FormatException($"Config.operation: Use {string.Join(", ", Operations)}.");

        if (request.MinScore is < 0 or > 1)
            throw new FormatException("Config.minScore: Use a number from 0 to 1.");

        if (request.Text?.Length > MaxTextLength)
            throw new FormatException($"Config.text: The text is longer than {MaxTextLength} characters.");

        return request;
    }

    /// <summary>The request as stored with the step run.</summary>
    public static string Serialize(WorkflowKnowledgeRequest request) => JsonSerializer.Serialize(request, _json);

    /// <summary>A stored request; null when the text is not one.</summary>
    public static WorkflowKnowledgeRequest Read(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonSerializer.Deserialize<WorkflowKnowledgeRequest>(json, _json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The texts of search results one after another, each under the name of its document, for a prompt.
    /// </summary>
    public static string Context(IEnumerable<(string DocumentName, string Text)> results)
        => string.Join("\n\n---\n\n", results.Select(r => $"[{r.DocumentName}]\n{r.Text}"));

    private static string ReadText(JsonNode node) => node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    private static string ReadScalar(JsonNode node) => node is JsonValue value
        ? value.GetValueKind() switch
        {
            JsonValueKind.String => value.GetValue<string>(),
            JsonValueKind.Number => value.ToJsonString(),
            _ => null,
        }
        : null;

    // An expression may give an object or a list (rows of a file); it is stored as its JSON.
    private static string ReadContent(JsonNode node) => node switch
    {
        null => null,
        JsonValue value when value.GetValueKind() == JsonValueKind.String => value.GetValue<string>(),
        JsonValue value when value.GetValueKind() == JsonValueKind.Null => null,
        _ => node.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }),
    };

    private static decimal? ReadNumber(JsonNode node, string path)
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

    // A count is a whole number: 2.5 is refused rather than silently made 2.
    private static int? ReadWholeNumber(JsonNode node, string path, int min, int max)
    {
        var number = ReadNumber(node, path);

        if (number == null)
            return null;

        if (number != decimal.Truncate(number.Value) || number < min || number > max)
            throw new FormatException($"{path}: Use a whole number from {min} to {max}.");

        return (int)number.Value;
    }

    private static void CheckNumber(JsonNode node, string path, decimal min, decimal max, bool wholeNumber)
    {
        if (node == null || node.GetValueKind() is JsonValueKind.Null || node.GetValueKind() == JsonValueKind.String && node.GetValue<string>().Contains("{{", StringComparison.Ordinal))
            return;

        var number = ReadNumber(node, path);

        if (wholeNumber && number != null && number != decimal.Truncate(number.Value))
            throw new FormatException($"{path}: Use a whole number from {min.ToString(CultureInfo.InvariantCulture)} to {max.ToString(CultureInfo.InvariantCulture)}.");

        if (number < min || number > max)
            throw new FormatException($"{path}: Use a number from {min.ToString(CultureInfo.InvariantCulture)} to {max.ToString(CultureInfo.InvariantCulture)}.");
    }
}
