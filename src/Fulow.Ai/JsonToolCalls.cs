using System.Text;
using System.Text.Json;

namespace Fulow.Ai;

/// <summary>
/// Tool calls for models that cannot make them: the tools are described in the system prompt, the model answers with one
/// JSON object, and that object becomes text or tool calls. Earlier calls and their results are written into the
/// conversation as text, so the provider sees no tool messages at all.
/// </summary>
public static class JsonToolCalls
{
    /// <summary>The request as the model sees it: no tools, JSON output, the tools and the answer format in the prompt.</summary>
    public static AiCompletionRequest Rewrite(AiCompletionRequest request)
    {
        var tools = new StringBuilder();

        foreach (var tool in request.Tools)
            tools.Append("- ").Append(tool.Name).Append(": ").Append(tool.Description).Append("\n  arguments: ").Append(tool.InputSchema).Append('\n');

        var prompt = $$$"""
            {{{request.SystemPrompt}}}

            <tools>
            {{{tools}}}</tools>
            Answer with one JSON object and nothing else.
            To call tools: {"tool_calls":[{"name":"<tool name>","arguments":{...}}]}
            To answer the user: {"text":"<your answer>"}
            Call only the tools listed above, with arguments that match their schema. Results come back in <tool-result> blocks.
            """;

        return request with { SystemPrompt = prompt, Tools = [], JsonOutput = true, Messages = [.. request.Conversation().Select(Flatten)] };
    }

    /// <summary>The model's JSON as an answer: text, tool calls, or the raw text when it is not the agreed JSON.</summary>
    public static AiCompletion Read(AiCompletion completion, IReadOnlyCollection<AiToolDefinition> tools)
    {
        var text = Unfence(completion.Text);

        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
                return completion;

            if (root.TryGetProperty("tool_calls", out var calls) && calls.ValueKind == JsonValueKind.Array && calls.GetArrayLength() > 0)
            {
                var read = new List<AiToolCall>();
                var i = 0;

                foreach (var call in calls.EnumerateArray())
                {
                    var name = call.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                    var arguments = call.TryGetProperty("arguments", out var a) && a.ValueKind == JsonValueKind.Object ? a.GetRawText() : "{}";

                    // An unknown name still becomes a call: the tool loop answers it with an error the model can read.
                    if (!string.IsNullOrWhiteSpace(name))
                        read.Add(new AiToolCall($"json_{Guid.NewGuid():N}_{i++}", name, arguments));
                }

                if (read.Count > 0)
                    return completion with { Text = string.Empty, ToolCalls = read, StopReason = "tool_use", ProviderContent = null };
            }

            if (root.TryGetProperty("text", out var answer) && answer.ValueKind == JsonValueKind.String)
                return completion with { Text = answer.GetString(), ToolCalls = [], ProviderContent = null };
        }
        catch (JsonException)
        {
        }

        return completion with { ProviderContent = null };
    }

    // Earlier tool calls and results, as text.
    private static AiMessage Flatten(AiMessage message)
    {
        if (message.ToolResults.Count > 0)
        {
            var results = string.Join("\n", message.ToolResults.Select(r => $"<tool-result name=\"{r.Name}\" error=\"{(r.IsError ? "true" : "false")}\">\n{r.Content}\n</tool-result>"));

            return new AiMessage { Role = AiMessageRole.User, Text = string.IsNullOrEmpty(message.Text) ? results : $"{message.Text}\n{results}" };
        }

        if (message.ToolCalls.Count > 0)
        {
            var calls = JsonSerializer.Serialize(new { tool_calls = message.ToolCalls.Select(c => new { name = c.Name, arguments = ParseOrEmpty(c.Arguments) }) });

            return new AiMessage { Role = message.Role, Text = calls };
        }

        return message.ProviderContent == null ? message : message with { ProviderContent = null };
    }

    private static JsonElement ParseOrEmpty(string arguments)
    {
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            using var empty = JsonDocument.Parse("{}");
            return empty.RootElement.Clone();
        }
    }

    // Small models often wrap JSON in a code fence.
    private static string Unfence(string text)
    {
        var trimmed = (text ?? string.Empty).Trim();

        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
            return trimmed;

        var start = trimmed.IndexOf('\n');
        var end = trimmed.LastIndexOf("```", StringComparison.Ordinal);

        return start > 0 && end > start ? trimmed[(start + 1)..end].Trim() : trimmed;
    }
}
