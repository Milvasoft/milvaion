using Milvaion.Application.Workflows.Expressions;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Workflows;

/// <summary>
/// What an Approval node asks, as it is stored in its step run when it starts to wait.
/// </summary>
public sealed record WorkflowApprovalRequest
{
    /// <summary>Title.</summary>
    public string Title { get; init; }

    /// <summary>Message.</summary>
    public string Message { get; init; }

    /// <summary>JSON Schema of the form an approver fills in; null when there is none.</summary>
    public JsonObject Form { get; init; }

    /// <summary>Roles that may answer.</summary>
    public List<string> ApproverRoles { get; init; } = [];

    /// <summary>Whether whoever holds a link may answer without signing in.</summary>
    public bool AllowLinkDecision { get; init; }

    /// <summary>Notification channels the approval is sent to.</summary>
    public List<string> Channels { get; init; } = [];

    /// <summary>The channels that took the message, recorded after it was sent.</summary>
    public List<WorkflowApprovalDelivery> SentTo { get; init; } = [];
}

/// <summary>
/// A channel that took the message of an approval.
/// </summary>
/// <param name="Channel">Name of the channel.</param>
/// <param name="Address">The addresses it went to, when they may be shown (e-mail addresses); null otherwise.</param>
/// <param name="SentAt">When, UTC.</param>
public sealed record WorkflowApprovalDelivery(string Channel, string Address, DateTime SentAt);

/// <summary>
/// Approval nodes.
/// </summary>
public static class WorkflowApprovals
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// What the node asks, with its title and message evaluated.
    /// </summary>
    /// <exception cref="FormatException">The title or the message cannot be evaluated.</exception>
    public static JsonObject CreateInput(JsonObject config, WorkflowExpressionContext context, DateTime at)
    {
        string Text(string field) => config?[field] is JsonNode node ? ToText(WorkflowTemplates.Evaluate(node, $"Config.{field}", context, at)) : null;

        var request = new WorkflowApprovalRequest
        {
            Title = Text("title"),
            Message = Text("message"),
            Form = config?["form"]?.DeepClone() as JsonObject,
            ApproverRoles = WorkflowDefinitionRules.ReadTexts(config?["approverRoles"], "Config.approverRoles"),
            AllowLinkDecision = config?["allowLinkDecision"] is JsonValue allow && allow.GetValueKind() == JsonValueKind.True,
            Channels = WorkflowDefinitionRules.ReadTexts(config?["channels"], "Config.channels"),
        };

        return JsonSerializer.SerializeToNode(request, _json)!.AsObject();
    }

    /// <summary>
    /// The stored input of an approval with the channels that took its message.
    /// </summary>
    public static string WithDeliveries(WorkflowApprovalRequest request, List<WorkflowApprovalDelivery> deliveries)
        => JsonSerializer.Serialize(request with { SentTo = deliveries }, _json);

    /// <summary>
    /// What a stored approval asks; null when the input cannot be read.
    /// </summary>
    public static WorkflowApprovalRequest Read(string input)
    {
        try
        {
            return input == null ? null : JsonSerializer.Deserialize<WorkflowApprovalRequest>(input, _json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The result of an answered approval.
    /// </summary>
    public static string CreateOutput(bool approved, string comment, JsonNode form, string respondedBy, string userName, string channel, string address, DateTime at)
        => new JsonObject
        {
            ["approved"] = approved,
            ["comment"] = comment,
            ["form"] = form?.DeepClone(),
            ["respondedBy"] = respondedBy,
            ["userName"] = userName,
            ["channel"] = channel,
            ["address"] = address,
            ["respondedAt"] = at,
        }.ToJsonString();

    private static string ToText(JsonNode value) => value is JsonValue text && text.GetValueKind() == JsonValueKind.String ? text.GetValue<string>() : value?.ToJsonString();
}
