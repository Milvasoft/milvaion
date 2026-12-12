using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Milvaion.Application.Features.Workflows.WorkflowTriggers;

/// <summary>
/// Settings of a public page that starts runs: a form, or a chat. Stored as JSON in <see cref="WorkflowTrigger.Config"/>.
/// The page is reached with the trigger's token, like a webhook.
/// </summary>
public sealed partial class WorkflowTriggerPage
{
    /// <summary>Longest a chat waits for the reply when no timeout is set, in seconds.</summary>
    public const int DefaultChatTimeoutSeconds = 60;

    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>Heading of the page.</summary>
    public string Title { get; set; }

    /// <summary>Text under the heading.</summary>
    public string Description { get; set; }

    /// <summary>Form: text of the button.</summary>
    public string SubmitLabel { get; set; }

    /// <summary>Form: what is shown after sending.</summary>
    public string SuccessMessage { get; set; }

    /// <summary>Chat: the first message, shown before the visitor writes.</summary>
    public string Welcome { get; set; }

    /// <summary>Chat: hint in the empty message box.</summary>
    public string Placeholder { get; set; }

    /// <summary>Chat: input field the message goes in. Default <c>message</c>.</summary>
    public string MessageField { get; set; }

    /// <summary>Chat: input field the visitor's conversation id goes in, for an agent's memory. Default <c>session</c>.</summary>
    public string SessionField { get; set; }

    /// <summary>Chat: field of the last step's result the reply is read from. Default <c>text</c>.</summary>
    public string ReplyField { get; set; }

    /// <summary>Sites that may embed the page in a frame, such as https://example.com. Empty: any site.</summary>
    public List<string> AllowedOrigins { get; set; } = [];

    /// <summary>The field the message goes in.</summary>
    [JsonIgnore]
    public string MessageKey => MessageField ?? "message";

    /// <summary>The field the conversation id goes in.</summary>
    [JsonIgnore]
    public string SessionKey => SessionField ?? "session";

    /// <summary>The field the reply is read from.</summary>
    [JsonIgnore]
    public string ReplyKey => ReplyField ?? "text";

    /// <summary>Path of the page in the UI.</summary>
    public static string GetPath(WorkflowTriggerKind kind, string token) => kind == WorkflowTriggerKind.Chat ? $"/c/{token}" : $"/f/{token}";

    /// <summary>Whether the kind is a public page.</summary>
    public static bool IsPage(WorkflowTriggerKind kind) => kind is WorkflowTriggerKind.Form or WorkflowTriggerKind.Chat;

    /// <summary>Whether the kind is reached with a token.</summary>
    public static bool HasToken(WorkflowTriggerKind kind) => kind == WorkflowTriggerKind.Webhook || IsPage(kind);

    /// <summary>
    /// Reads and checks the settings.
    /// </summary>
    public static WorkflowTriggerPage Parse(WorkflowTriggerKind kind, JsonNode json, out List<string> errors)
    {
        errors = [];

        WorkflowTriggerPage page;

        try
        {
            page = json is null ? new WorkflowTriggerPage() : json.Deserialize<WorkflowTriggerPage>(_jsonOptions) ?? new WorkflowTriggerPage();
        }
        catch (JsonException ex)
        {
            errors.Add($"The settings cannot be read: {ex.Message}");
            return null;
        }

        page.Title = Clean(page.Title);
        page.Description = Clean(page.Description);
        page.SubmitLabel = Clean(page.SubmitLabel);
        page.SuccessMessage = Clean(page.SuccessMessage);
        page.Welcome = Clean(page.Welcome);
        page.Placeholder = Clean(page.Placeholder);
        page.MessageField = Clean(page.MessageField);
        page.SessionField = Clean(page.SessionField);
        page.ReplyField = Clean(page.ReplyField);
        page.AllowedOrigins = [.. (page.AllowedOrigins ?? []).Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => o.Trim().TrimEnd('/').ToLowerInvariant()).Distinct()];

        Check(errors, page.Title, "title", 200);
        Check(errors, page.Description, "description", 2000);
        Check(errors, page.SubmitLabel, "submitLabel", 50);
        Check(errors, page.SuccessMessage, "successMessage", 1000);
        Check(errors, page.Welcome, "welcome", 1000);
        Check(errors, page.Placeholder, "placeholder", 200);

        foreach (var (value, name) in new[] { (page.MessageField, "messageField"), (page.SessionField, "sessionField"), (page.ReplyField, "replyField") })
        {
            if (value != null && !FieldRegex().IsMatch(value))
                errors.Add($"{name}: Use 1 to 64 letters, digits, '_' and '-'.");
        }

        if (page.MessageField != null && page.MessageField == page.SessionField)
            errors.Add("sessionField: It must differ from the message field.");

        if (page.AllowedOrigins.Count > 20 || page.AllowedOrigins.Any(o => !OriginRegex().IsMatch(o)))
            errors.Add("allowedOrigins: At most 20 origins such as https://example.com, without a path.");

        if (kind != WorkflowTriggerKind.Chat)
        {
            page.Welcome = page.Placeholder = page.MessageField = page.SessionField = page.ReplyField = null;
        }
        else
        {
            page.SubmitLabel = page.SuccessMessage = null;
        }

        return errors.Count == 0 ? page : null;
    }

    /// <summary>Reads stored settings.</summary>
    public static WorkflowTriggerPage Read(string json) => string.IsNullOrWhiteSpace(json) ? new WorkflowTriggerPage() : JsonSerializer.Deserialize<WorkflowTriggerPage>(json, _jsonOptions) ?? new WorkflowTriggerPage();

    /// <summary>The settings as stored.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, _jsonOptions);

    /// <summary>
    /// The reply of a chat run: <see cref="ReplyKey"/> of a result, a result that is text, or the first text found.
    /// </summary>
    public string ReadReply(JsonObject results)
    {
        foreach (var (_, result) in results ?? [])
        {
            if (result is JsonObject obj && obj[ReplyKey] is JsonValue value && value.TryGetValue<string>(out var text))
                return text;
        }

        foreach (var (_, result) in results ?? [])
        {
            if (result is JsonValue value && value.TryGetValue<string>(out var text))
                return text;
        }

        return null;
    }

    private static string Clean(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static void Check(List<string> errors, string value, string name, int max)
    {
        if (value?.Length > max)
            errors.Add($"{name}: At most {max} characters.");
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex FieldRegex();

    [GeneratedRegex(@"^https?://[a-z0-9.-]+(:\d{1,5})?$")]
    private static partial Regex OriginRegex();
}
