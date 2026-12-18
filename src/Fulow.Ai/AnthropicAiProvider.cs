using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Messages;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fulow.Ai;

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

    // Models that refused the effort parameter: older and smaller ones have none.
    private readonly ConcurrentDictionary<string, byte> _withoutEffort = new(StringComparer.OrdinalIgnoreCase);

    public AiProviderType Type => AiProviderType.Anthropic;

    public async Task<AiCompletion> CompleteAsync(AiCompletionRequest request, CancellationToken cancellationToken)
    {
        Message response;
        var accepted = Accepted(request);

        try
        {
            try
            {
                response = await GetClient(request).Messages.Create(BuildParameters(accepted), cancellationToken);
            }
            catch (AnthropicBadRequestException ex) when (accepted.Effort != null && ex.Message.Contains("effort", StringComparison.OrdinalIgnoreCase))
            {
                // Effort is a hint: a model that has no such setting answers without it.
                _withoutEffort.TryAdd(request.Model ?? FallbackModel, 0);
                response = await GetClient(request).Messages.Create(BuildParameters(Accepted(request)), cancellationToken);
            }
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

        return ToCompletion(blocks, response.Model.Raw(), stopReason, Usage.From(response.Usage), Binding(request));
    }

    public async IAsyncEnumerable<AiStreamEvent> StreamAsync(AiCompletionRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var blocks = new SortedDictionary<long, JsonObject>();
        string model = null, stopReason = null;
        var usage = new Usage();

        var events = GetClient(request).Messages.CreateStreaming(BuildParameters(Accepted(request)), cancellationToken).MapErrors(MapError, cancellationToken);

        await foreach (var streamEvent in events)
        {
            if (streamEvent.TryPickStart(out var start))
            {
                model = start.Message.Model.Raw();
                usage = Usage.From(start.Message.Usage);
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
                usage = usage.With(messageDelta.Usage);

                if (stopReason == "refusal")
                    throw Refusal(messageDelta.Delta.StopDetails);
            }
        }

        yield return new AiStreamEvent { Completion = ToCompletion(new JsonArray([.. blocks.Values]), model, stopReason, usage, Binding(request)) };
    }

    private static void Append(JsonObject block, string property, string text) => block[property] = block[property]?.GetValue<string>() + text;

    private static AiCompletion ToCompletion(JsonArray blocks, string model, string stopReason, Usage usage, string binding)
    {
        // Reasoning is signed for the system prompt and the tools it was made under; the mark says which, so that it is sent
        // back only to a request that has the same (see ToMessages).
        foreach (var block in blocks.OfType<JsonObject>().Where(b => BlockType(b) is "thinking" or "redacted_thinking"))
            block["binding"] = binding;

        return NewCompletion(blocks, model, stopReason, usage);
    }

    /// <summary>
    /// What reasoning blocks are bound to: the model, the system prompt and the tools of the request. Anthropic refuses a block
    /// sent back under other ones ("bound to a different conversation"), as happens when a conversation loads more tools.
    /// </summary>
    internal static string Binding(AiCompletionRequest request)
    {
        var text = new StringBuilder().Append(request.Model ?? FallbackModel).Append('\u0001').Append(SystemOf(request));

        foreach (var tool in request.Tools)
            text.Append('\u0001').Append(tool.Name).Append('\u0002').Append(tool.Description).Append('\u0002').Append(tool.InputSchema);

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..24];
    }

    private static string SystemOf(AiCompletionRequest request) => request.JsonOutput
        ? string.IsNullOrWhiteSpace(request.SystemPrompt) ? AiPromptHelper.JsonInstruction : $"{request.SystemPrompt}\n\n{AiPromptHelper.JsonInstruction}"
        : request.SystemPrompt;

    private static AiCompletion NewCompletion(JsonArray blocks, string model, string stopReason, Usage usage) => new()
    {
        Text = string.Concat(blocks.Where(b => BlockType(b) == "text").Select(b => b["text"]?.GetValue<string>())),
        ToolCalls = [.. blocks.Where(b => BlockType(b) == "tool_use").Select(b => new AiToolCall(b["id"]!.GetValue<string>(), b["name"]!.GetValue<string>(), AiPromptHelper.EmptyObjectIfBlank(b["input"]?.GetValue<string>())))],
        ProviderContent = new AiProviderContent(AiProviderType.Anthropic, blocks.ToJsonString()),
        Model = model,
        StopReason = NormalizeStopReason(stopReason),
        InputTokens = usage.Total,
        OutputTokens = usage.Output,
        CacheReadTokens = usage.CacheRead,
        CacheWriteTokens = usage.CacheWrite,
    };

    /// <summary>
    /// Token counts as Anthropic reports them: its input count leaves out what was read from or written to the cache, so the
    /// total adds them up. A stream reports the input when it starts and the output (and sometimes the cache) as it ends.
    /// </summary>
    internal readonly record struct Usage(long? Input, long? Output, long? CacheRead, long? CacheWrite)
    {
        public long? Total => Input == null && CacheRead == null && CacheWrite == null ? null : (Input ?? 0) + (CacheRead ?? 0) + (CacheWrite ?? 0);

        public static Usage From(Anthropic.Models.Messages.Usage usage) => usage == null ? default : new(usage.InputTokens, usage.OutputTokens, usage.CacheReadInputTokens, usage.CacheCreationInputTokens);

        public Usage With(MessageDeltaUsage delta) => delta == null ? this : new(delta.InputTokens ?? Input, delta.OutputTokens, delta.CacheReadInputTokens ?? CacheRead, delta.CacheCreationInputTokens ?? CacheWrite);
    }

    private static string BlockType(JsonNode block) => block["type"]!.GetValue<string>();

    // A block stored before the mark existed is bound to something unknown, and is left out.
    private static bool Bound(JsonNode block, string binding) => block["binding"]?.GetValue<string>() == binding;

    private AnthropicClient GetClient(AiCompletionRequest request) => BoundedClientCache.GetOrAdd(_clients, (request.ApiKey, request.Config.BaseUrl, request.Config.TimeoutSeconds, AiServiceCollectionExtensions.HttpClientFor(request.Config)), CreateClient);

    private AiCompletionRequest Accepted(AiCompletionRequest request)
        => request.Effort != null && _withoutEffort.ContainsKey(request.Model ?? FallbackModel) ? request with { Effort = null } : request;

    internal static MessageCreateParams BuildParameters(AiCompletionRequest request)
    {
        var system = SystemOf(request);

        var cache = CacheControl(request.Cache);
        var tools = request.Tools.Select((t, index) => new ToolUnion(new Tool
        {
            Name = t.Name,
            Description = t.Description,
            InputSchema = InputSchema.FromRawUnchecked(ParseObject(t.InputSchema)),
            // The tools come first in what the model reads: a mark after the last one keeps them for every call that has the same tools.
            CacheControl = index == request.Tools.Count - 1 ? cache : null,
        })).ToList();

        return new MessageCreateParams
        {
            Model = request.Model ?? FallbackModel,
            MaxTokens = request.MaxTokens,
            // A mark after the system prompt keeps the tools and the instructions together; one at the top level moves with
            // the conversation and keeps everything up to its last message for the next call.
            System = string.IsNullOrWhiteSpace(system) ? null : cache == null ? system : new List<TextBlockParam> { new() { Text = system, CacheControl = cache } },
            CacheControl = cache,
            Messages = ToMessages(request.Conversation(), request.StableSystemPrompt, Binding(request)),
            Tools = tools.Count == 0 ? null : tools,
            OutputConfig = ParseEffort(request.Effort) is { } effort ? new OutputConfig { Effort = effort } : null,
        };
    }

    /// <summary>The cache mark for a policy, or null when nothing is to be cached.</summary>
    internal static CacheControlEphemeral CacheControl(AiCachePolicy policy) => policy switch
    {
        AiCachePolicy.Off => null,
        AiCachePolicy.Long => new CacheControlEphemeral { Ttl = Ttl.Ttl1h },
        _ => new CacheControlEphemeral(),
    };

    /// <summary>
    /// The conversation as Anthropic takes it. Reasoning blocks are signed for the system prompt they were made under. A caller
    /// that keeps that prompt the same for the whole conversation (<see cref="AiCompletionRequest.StableSystemPrompt"/>) gets
    /// them back on every turn, so the conversation stays in the prompt cache. For the others a block of an earlier turn could
    /// be refused as bound to another prompt: only the turn in progress - everything after the user's last message, where a
    /// tool loop needs its reasoning back - keeps them; earlier turns go without, which the API allows. Either way a block goes
    /// back only under the system prompt and tools it was made under (<see cref="Binding"/>): once a conversation loads more
    /// tools or its prompt changes, the reasoning before that is left out rather than refused.
    /// </summary>
    private static List<MessageParam> ToMessages(IEnumerable<AiMessage> conversation, bool stableSystemPrompt, string binding)
    {
        var messages = conversation.ToList();
        var lastUser = stableSystemPrompt ? -1 : messages.FindLastIndex(m => m.Role == AiMessageRole.User);

        return [.. messages.Select((message, index) => ToMessage(message, keepReasoning: index > lastUser, binding))];
    }

    private static ContentBlockParam Attachment(AiAttachment attachment) => attachment.IsPdf
        ? new DocumentBlockParam { Source = new Base64PdfSource { Data = Convert.ToBase64String(attachment.Data) }, Title = attachment.Name }
        : new ImageBlockParam { Source = new Base64ImageSource { Data = Convert.ToBase64String(attachment.Data), MediaType = attachment.MediaType.ToLowerInvariant() } };

    private static MessageParam ToMessage(AiMessage message, bool keepReasoning, string binding)
    {
        if (message.Role == AiMessageRole.User)
        {
            if (message.Attachments.Count == 0)
                return new UserMessageParam { Content = message.Text };

            List<ContentBlockParam> parts = [.. message.Attachments.Select(Attachment)];
            parts.Add(new TextBlockParam { Text = string.IsNullOrEmpty(message.Text) ? "(attached)" : message.Text });

            return new UserMessageParam { Content = parts };
        }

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
                    case "thinking" when keepReasoning && Bound(block, binding):
                        content.Add(new ThinkingBlockParam { Thinking = block["thinking"]?.GetValue<string>() ?? string.Empty, Signature = block["signature"]?.GetValue<string>() ?? string.Empty });
                        break;
                    case "redacted_thinking" when keepReasoning && Bound(block, binding):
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
