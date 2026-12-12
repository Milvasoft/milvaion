using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Messages;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Ai;

/// <summary>
/// Claude through the official Anthropic SDK (Messages API).
/// </summary>
public class AnthropicAiProvider(IHttpClientFactory httpClientFactory) : IAiProvider
{
    /// <summary>
    /// Model used when neither job data nor configuration names one.
    /// </summary>
    public const string FallbackModel = "claude-opus-5-5";

    private readonly ConcurrentDictionary<(string ApiKey, string BaseUrl, int Timeout, string Http), AnthropicClient> _clients = new();

    public AiProviderType Type => AiProviderType.Anthropic;

    public async Task<AiCompletion> CompleteAsync(AiCompletionRequest request, CancellationToken cancellationToken)
    {
        Message response;

        try
        {
            response = await GetClient(request).Messages.Create(BuildParameters(request), cancellationToken);
        }
        catch (Exception ex) when (MapError(ex) is { } mapped)
        {
            throw mapped;
        }

        var stopReason = response.StopReason?.Raw();

        if (stopReason == "refusal")
            throw Refusal(response.StopDetails);

        var blocks = new JsonArray();

        foreach (var block in response.Content)
        {
            if (block.TryPickText(out var text))
                blocks.Add(new JsonObject { ["type"] = "text", ["text"] = text.Text });
            else if (block.TryPickThinking(out var thinking))
                blocks.Add(new JsonObject { ["type"] = "thinking", ["thinking"] = thinking.Thinking, ["signature"] = thinking.Signature });
            else if (block.TryPickRedactedThinking(out var redacted))
                blocks.Add(new JsonObject { ["type"] = "redacted_thinking", ["data"] = redacted.Data });
            else if (block.TryPickToolUse(out var toolUse))
                blocks.Add(new JsonObject { ["type"] = "tool_use", ["id"] = toolUse.ID, ["name"] = toolUse.Name, ["input"] = JsonSerializer.Serialize(toolUse.Input) });
        }

        return ToCompletion(blocks, response.Model.Raw(), stopReason, response.Usage?.InputTokens, response.Usage?.OutputTokens);
    }

    public async IAsyncEnumerable<AiStreamEvent> StreamAsync(AiCompletionRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var blocks = new SortedDictionary<long, JsonObject>();
        string model = null, stopReason = null;
        long? inputTokens = null, outputTokens = null;

        var events = GetClient(request).Messages.CreateStreaming(BuildParameters(request), cancellationToken).MapErrors(MapError, cancellationToken);

        await foreach (var streamEvent in events)
        {
            if (streamEvent.TryPickStart(out var start))
            {
                model = start.Message.Model.Raw();
                inputTokens = start.Message.Usage?.InputTokens;
            }
            else if (streamEvent.TryPickContentBlockStart(out var blockStart))
            {
                if (blockStart.ContentBlock.TryPickText(out var textStart))
                    blocks[blockStart.Index] = new JsonObject { ["type"] = "text", ["text"] = textStart.Text };
                else if (blockStart.ContentBlock.TryPickThinking(out var thinkingStart))
                    blocks[blockStart.Index] = new JsonObject { ["type"] = "thinking", ["thinking"] = thinkingStart.Thinking, ["signature"] = thinkingStart.Signature };
                else if (blockStart.ContentBlock.TryPickRedactedThinking(out var redacted))
                    blocks[blockStart.Index] = new JsonObject { ["type"] = "redacted_thinking", ["data"] = redacted.Data };
                else if (blockStart.ContentBlock.TryPickToolUse(out var toolUse))
                    blocks[blockStart.Index] = new JsonObject { ["type"] = "tool_use", ["id"] = toolUse.ID, ["name"] = toolUse.Name, ["input"] = string.Empty };
            }
            else if (streamEvent.TryPickContentBlockDelta(out var block) && blocks.TryGetValue(block.Index, out var current))
            {
                if (block.Delta.TryPickText(out var text))
                {
                    Append(current, "text", text.Text);

                    yield return new AiStreamEvent { Text = text.Text };
                }
                else if (block.Delta.TryPickThinking(out var thinking))
                    Append(current, "thinking", thinking.Thinking);
                else if (block.Delta.TryPickSignature(out var signature))
                    current["signature"] = signature.Signature;
                else if (block.Delta.TryPickInputJson(out var input))
                    Append(current, "input", input.PartialJson);
            }
            else if (streamEvent.TryPickDelta(out var messageDelta))
            {
                stopReason = messageDelta.Delta.StopReason?.Raw() ?? stopReason;
                outputTokens = messageDelta.Usage?.OutputTokens ?? outputTokens;

                if (stopReason == "refusal")
                    throw Refusal(messageDelta.Delta.StopDetails);
            }
        }

        yield return new AiStreamEvent { Completion = ToCompletion(new JsonArray([.. blocks.Values]), model, stopReason, inputTokens, outputTokens) };
    }

    private static void Append(JsonObject block, string property, string text) => block[property] = block[property]?.GetValue<string>() + text;

    private static AiCompletion ToCompletion(JsonArray blocks, string model, string stopReason, long? inputTokens, long? outputTokens) => new()
    {
        Text = string.Concat(blocks.Where(b => BlockType(b) == "text").Select(b => b["text"]?.GetValue<string>())),
        ToolCalls = [.. blocks.Where(b => BlockType(b) == "tool_use").Select(b => new AiToolCall(b["id"]!.GetValue<string>(), b["name"]!.GetValue<string>(), AiPromptHelper.EmptyObjectIfBlank(b["input"]?.GetValue<string>())))],
        ProviderContent = new AiProviderContent(AiProviderType.Anthropic, blocks.ToJsonString()),
        Model = model,
        StopReason = NormalizeStopReason(stopReason),
        InputTokens = inputTokens,
        OutputTokens = outputTokens,
    };

    private static string BlockType(JsonNode block) => block["type"]!.GetValue<string>();

    private AnthropicClient GetClient(AiCompletionRequest request) => BoundedClientCache.GetOrAdd(_clients, (request.ApiKey, request.Config.BaseUrl, request.Config.TimeoutSeconds, AiServiceCollectionExtensions.HttpClientFor(request.Config)), CreateClient);

    internal static MessageCreateParams BuildParameters(AiCompletionRequest request)
    {
        var system = request.JsonOutput
            ? string.IsNullOrWhiteSpace(request.SystemPrompt) ? AiPromptHelper.JsonInstruction : $"{request.SystemPrompt}\n\n{AiPromptHelper.JsonInstruction}"
            : request.SystemPrompt;

        return new MessageCreateParams
        {
            Model = request.Model ?? FallbackModel,
            MaxTokens = request.MaxTokens,
            System = string.IsNullOrWhiteSpace(system) ? null : system,
            Messages = ToMessages(request.Conversation()),
            Tools = request.Tools.Count == 0 ? null : [.. request.Tools.Select(t => new ToolUnion(new Tool { Name = t.Name, Description = t.Description, InputSchema = InputSchema.FromRawUnchecked(ParseObject(t.InputSchema)) }))],
            OutputConfig = ParseEffort(request.Effort) is { } effort ? new OutputConfig { Effort = effort } : null,
        };
    }

    /// <summary>
    /// The conversation as Anthropic takes it. Reasoning blocks are signed for the system prompt they were made under, and
    /// callers rebuild that prompt each turn (with the date and the page the user is on), so a block of an earlier turn would
    /// be refused as bound to another prompt. Only the turn in progress - everything after the user's last message, where a
    /// tool loop needs its reasoning back - keeps them; earlier turns go without, which the API allows.
    /// </summary>
    private static List<MessageParam> ToMessages(IEnumerable<AiMessage> conversation)
    {
        var messages = conversation.ToList();
        var lastUser = messages.FindLastIndex(m => m.Role == AiMessageRole.User);

        return [.. messages.Select((message, index) => ToMessage(message, keepReasoning: index > lastUser))];
    }

    private static MessageParam ToMessage(AiMessage message, bool keepReasoning)
    {
        if (message.Role == AiMessageRole.User)
            return new UserMessageParam { Content = message.Text };

        if (message.Role == AiMessageRole.Tool)
        {
            List<ContentBlockParam> results = [.. message.ToolResults.Select(r => (ContentBlockParam)new ToolResultBlockParam { ToolUseID = r.CallId, Content = r.Content ?? string.Empty, IsError = r.IsError })];

            return new UserMessageParam { Content = results };
        }

        List<ContentBlockParam> content = [];

        if (message.ProviderContent?.Provider == AiProviderType.Anthropic && JsonNode.Parse(message.ProviderContent.Json) is JsonArray blocks)
        {
            // Sent back as it came: reasoning blocks are signed and belong to their place in the conversation.
            foreach (var block in blocks)
            {
                switch (BlockType(block))
                {
                    case "text" when block["text"]?.GetValue<string>() is { Length: > 0 } text:
                        content.Add(new TextBlockParam { Text = text });
                        break;
                    case "thinking" when keepReasoning:
                        content.Add(new ThinkingBlockParam { Thinking = block["thinking"]?.GetValue<string>() ?? string.Empty, Signature = block["signature"]?.GetValue<string>() ?? string.Empty });
                        break;
                    case "redacted_thinking" when keepReasoning:
                        content.Add(new RedactedThinkingBlockParam { Data = block["data"]!.GetValue<string>() });
                        break;
                    case "tool_use":
                        content.Add(new ToolUseBlockParam { ID = block["id"]!.GetValue<string>(), Name = block["name"]!.GetValue<string>(), Input = ParseObject(block["input"]?.GetValue<string>()) });
                        break;
                }
            }
        }
        else
        {
            if (!string.IsNullOrEmpty(message.Text))
                content.Add(new TextBlockParam { Text = message.Text });

            foreach (var call in message.ToolCalls)
                content.Add(new ToolUseBlockParam { ID = call.Id, Name = call.Name, Input = ParseObject(call.Arguments) });
        }

        // A turn that held only reasoning would be empty without it, and the API refuses an empty message.
        if (content.Count == 0)
            content.Add(new TextBlockParam { Text = "…" });

        return new AssistantMessageParam { Content = content };
    }

    /// <summary>
    /// The properties of a JSON object. Empty for anything else: arguments that were cut off are answered with an error.
    /// </summary>
    private static Dictionary<string, JsonElement> ParseObject(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(AiPromptHelper.EmptyObjectIfBlank(json)) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static AiProviderException MapError(Exception exception) => exception switch
    {
        AnthropicRateLimitException ex => new AiProviderException($"Anthropic rate limit: {ex.Message}", true, ex),
        // Bad request, wrong key, unknown model: the same request fails again.
        Anthropic4xxException ex => new AiProviderException($"Anthropic rejected the request: {ex.Message}", false, ex),
        AnthropicApiException ex => new AiProviderException($"Anthropic API error: {ex.Message}", true, ex),
        // An error event in the middle of a stream (usually overloaded).
        AnthropicSseException ex => new AiProviderException($"Anthropic API error: {ex.Message}", true, ex),
        HttpRequestException or AnthropicIOException => new AiProviderException($"Could not reach the Anthropic API: {exception.Message}", true, exception),
        _ => null
    };

    private static AiProviderException Refusal(RefusalStopDetails stopDetails)
    {
        var details = stopDetails is { } d ? $" ({d.Category}: {d.Explanation})" : string.Empty;

        return new AiProviderException($"Claude declined the request{details}.", false);
    }

    private static string NormalizeStopReason(string stopReason) => stopReason == "end_turn" ? "end" : stopReason;

    private AnthropicClient CreateClient((string ApiKey, string BaseUrl, int Timeout, string Http) key) => string.IsNullOrWhiteSpace(key.BaseUrl)
        ? new AnthropicClient { ApiKey = key.ApiKey, Timeout = TimeSpan.FromSeconds(key.Timeout), HttpClient = httpClientFactory.CreateClient(key.Http) }
        : new AnthropicClient { ApiKey = key.ApiKey, Timeout = TimeSpan.FromSeconds(key.Timeout), BaseUrl = key.BaseUrl, HttpClient = httpClientFactory.CreateClient(key.Http) };

    private static Effort? ParseEffort(string effort) => effort?.Trim().ToLowerInvariant() switch
    {
        "low" => Effort.Low,
        "medium" => Effort.Medium,
        "high" => Effort.High,
        "xhigh" => Effort.Xhigh,
        "max" => Effort.Max,
        _ => (Effort?)null
    };
}
