using Milvaion.Application.Workflows;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Milvaion.Application.Features.Ai.Agents;

/// <summary>
/// Configuration of an agent step. Expressions are not evaluated in it: what other steps produced belongs in the input.
/// </summary>
public sealed partial record AgentStepConfig
{
    /// <summary>The longest instructions.</summary>
    public const int MaxInstructionsLength = 50_000;

    /// <summary>The most tools of a step, where every tool of an MCP server counts.</summary>
    public const int MaxTools = 64;

    /// <summary>Entry of <see cref="ApproveTools"/> that stands for every tool.</summary>
    public const string AllTools = "*";

    /// <summary>Name of the AI connection.</summary>
    public string Connection { get; init; }

    /// <summary>Model; the default model of the connection when empty.</summary>
    public string Model { get; init; }

    /// <summary>What the agent is to do.</summary>
    public string Instructions { get; init; }

    /// <summary>What it may use.</summary>
    public IReadOnlyList<AgentToolConfig> Tools { get; init; } = [];

    /// <summary>Model calls at most.</summary>
    public int MaxTurns { get; init; } = 10;

    /// <summary>Tokens, in and out, at most.</summary>
    public long MaxTokens { get; init; } = 100_000;

    /// <summary>Output tokens per model call at most.</summary>
    public int MaxOutputTokens { get; init; } = 4096;

    /// <summary>
    /// Tools whose calls wait for an approval, by the names the model sees; "*" for all. Without the list every call waits, except knowledge base searches.
    /// An empty list lets every call run.
    /// </summary>
    public IReadOnlyList<string> ApproveTools { get; init; }

    /// <summary>
    /// What the agent remembers of earlier runs with the same conversation key; nothing when null.
    /// </summary>
    public AgentMemoryConfig Memory { get; init; }

    /// <summary>
    /// Whether a call of the tool waits for an approval. Nothing but the configuration decides it.
    /// </summary>
    public bool NeedsApproval(string toolName) => ApproveTools == null
        // A knowledge base search only reads, so it waits only when it is named.
        ? !(Tools ?? []).Any(t => t.Kind == AgentToolKind.KnowledgeBase && string.Equals(t.Name, toolName, StringComparison.Ordinal))
        : ApproveTools.Contains(AllTools) || ApproveTools.Contains(toolName, StringComparer.Ordinal);

    /// <summary>
    /// The problems of the configuration. Call it when a workflow is saved.
    /// </summary>
    public List<string> Check()
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(Connection))
            errors.Add("connection: It is required.");

        if (string.IsNullOrWhiteSpace(Instructions))
            errors.Add("instructions: They are required.");
        else if (Instructions.Length > MaxInstructionsLength)
            errors.Add($"instructions: They may be at most {MaxInstructionsLength} characters.");

        // Other steps' results must not become instructions, and a secret must not reach the model.
        if (Instructions?.Contains("{{", StringComparison.Ordinal) == true)
            errors.Add("instructions: Expressions and secret references are not allowed here. Put data into the input.");

        if (MaxTurns is < 1 or > 50)
            errors.Add("maxTurns: It must be between 1 and 50.");

        if (MaxTokens is < 1_000 or > 10_000_000)
            errors.Add("maxTokens: It must be between 1000 and 10000000.");

        if (MaxOutputTokens is < 1 or > 128_000)
            errors.Add("maxOutputTokens: It must be between 1 and 128000.");

        var names = new List<string>();

        for (var i = 0; i < (Tools?.Count ?? 0); i++)
            Tools[i].Check($"tools[{i}]", errors, names);

        if (names.Count > MaxTools)
            errors.Add($"tools: There may be at most {MaxTools}.");

        errors.AddRange(names.GroupBy(n => n, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => $"tools: The name '{g.Key}' is used more than once."));

        Memory?.Check(errors);

        // A misspelled name would silently let a tool run without an approval.
        errors.AddRange((ApproveTools ?? []).Where(n => n != AllTools && !names.Contains(n, StringComparer.Ordinal)).Select(n => $"approveTools: There is no tool '{n}'."));

        return errors;
    }

    [GeneratedRegex("^[a-zA-Z0-9_-]{1,64}$")]
    internal static partial Regex NameRegex();
}

/// <summary>
/// What a tool of an agent is.
/// </summary>
public enum AgentToolKind
{
    /// <summary>A job.</summary>
    Job = 0,

    /// <summary>A workflow.</summary>
    Workflow = 1,

    /// <summary>A tool of an external MCP server.</summary>
    Mcp = 2,

    /// <summary>A search in a knowledge base of the project.</summary>
    KnowledgeBase = 3
}

/// <summary>
/// The conversation an agent remembers: earlier runs whose input has the same value in <see cref="KeyField"/> are told to
/// it, what it was asked and what it answered, before the input of the run.
/// </summary>
public sealed record AgentMemoryConfig
{
    /// <summary>Field of the input whose value says who the conversation is with, such as a session or user id.</summary>
    public string KeyField { get; init; }

    /// <summary>How many earlier messages, questions and answers, are told to the model at most.</summary>
    public int MaxMessages { get; init; } = 20;

    /// <summary>Days a message is kept.</summary>
    public int TtlDays { get; init; } = 30;

    internal void Check(List<string> errors)
    {
        if (KeyField == null || !KeyFieldRegex().IsMatch(KeyField))
            errors.Add("memory.keyField: Name a field of the input: 1 to 64 letters, digits, '_', '.' and '-'.");

        if (MaxMessages is < 2 or > 100)
            errors.Add("memory.maxMessages: It must be between 2 and 100.");

        if (TtlDays is < 1 or > 365)
            errors.Add("memory.ttlDays: It must be between 1 and 365.");
    }

    private static readonly Regex _keyField = new("^[a-zA-Z0-9_.-]{1,64}$", RegexOptions.Compiled);

    private static Regex KeyFieldRegex() => _keyField;
}

/// <summary>
/// One job, one workflow, or one MCP server with the tools the agent may use.
/// </summary>
public sealed record AgentToolConfig
{
    /// <summary>What it is.</summary>
    public AgentToolKind Kind { get; init; }

    /// <summary>Name of the tool, or of the MCP server: the model sees a server's tools as <c>name__tool</c>.</summary>
    public string Name { get; init; }

    /// <summary>The job or workflow.</summary>
    public Guid? Id { get; init; }

    /// <summary>What the model is told about a job or workflow instead of its own description.</summary>
    public string Description { get; init; }

    /// <summary>JSON Schema of the arguments of a job or workflow instead of its own. Calls that do not fit are not run.</summary>
    public JsonObject InputSchema { get; init; }

    /// <summary>Address of the MCP server. It must be on the list of the administrator.</summary>
    public string Url { get; init; }

    /// <summary>Headers sent to the MCP server. Values may refer to secrets.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; }

    /// <summary>Name or id of the knowledge base a <see cref="AgentToolKind.KnowledgeBase"/> tool searches.</summary>
    public string KnowledgeBase { get; init; }

    /// <summary>How many passages a knowledge base search returns; 5 when not set.</summary>
    public int? TopK { get; init; }

    /// <summary>Tools of the MCP server the agent may use. Others it has, now or later, are not offered.</summary>
    public IReadOnlyList<string> McpTools { get; init; }

    /// <summary>Name the model sees for a tool of this MCP server.</summary>
    public string McpToolName(string tool) => $"{Name}__{tool}";

    internal void Check(string path, List<string> errors, List<string> names)
    {
        if (Name == null || !AgentStepConfig.NameRegex().IsMatch(Name))
        {
            errors.Add($"{path}.name: Use 1 to 64 letters, digits, '_' and '-'.");
            return;
        }

        switch (Kind)
        {
            case AgentToolKind.Job or AgentToolKind.Workflow:
                names.Add(Name);

                if (Id is null || Id == Guid.Empty)
                    errors.Add($"{path}.id: It is required.");

                if (InputSchema != null)
                    errors.AddRange(WorkflowInputSchema.CheckSchema(InputSchema).Select(e => $"{path}: {e}"));

                break;

            case AgentToolKind.Mcp:
                if (!Uri.TryCreate(Url, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") || url.UserInfo.Length > 0 || Url.Contains("{{", StringComparison.Ordinal))
                    errors.Add($"{path}.url: It must be a web address without a user name and without expressions.");

                if (McpTools is not { Count: > 0 })
                    errors.Add($"{path}.mcpTools: Name the tools the agent may use.");

                foreach (var tool in McpTools ?? [])
                {
                    if (tool == null || !AgentStepConfig.NameRegex().IsMatch(McpToolName(tool)))
                        errors.Add($"{path}.mcpTools: '{tool}' cannot be used; with the name of the server it must be 1 to 64 letters, digits, '_' and '-'.");
                    else
                        names.Add(McpToolName(tool));
                }

                break;

            case AgentToolKind.KnowledgeBase:
                names.Add(Name);

                if (string.IsNullOrWhiteSpace(KnowledgeBase))
                    errors.Add($"{path}.knowledgeBase: Choose a knowledge base.");

                if (TopK is < 1 or > 20)
                    errors.Add($"{path}.topK: It must be between 1 and 20.");

                break;

            default:
                errors.Add($"{path}.kind: It is not known.");
                break;
        }
    }
}
