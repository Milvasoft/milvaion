using Milvaion.Application.Features.Ai.Agents;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Milvaion.Application.Workflows;

/// <summary>
/// Agent nodes. The configuration of the node is an <see cref="AgentStepConfig"/>; the node's step run (iteration 0)
/// is the step, and every iteration of the agent is a step run of the node with iteration <c>index + 1</c>.
/// </summary>
public static class WorkflowAgents
{
    private static readonly JsonSerializerOptions _config = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    /// <summary>
    /// The configuration of an Agent node.
    /// </summary>
    /// <exception cref="FormatException">It cannot be read, or <see cref="AgentStepConfig.Check"/> finds problems.</exception>
    public static AgentStepConfig ReadConfig(JsonObject config)
    {
        AgentStepConfig read;

        try
        {
            read = WithoutNulls(config)?.Deserialize<AgentStepConfig>(_config);
        }
        catch (JsonException ex)
        {
            throw new FormatException($"Config: It cannot be read as an agent configuration. {ex.Message}");
        }

        if (read == null)
            throw new FormatException("Config: An agent needs a configuration.");

        if (read.Check() is { Count: > 0 } errors)
            throw new FormatException($"Config.{string.Join($" Config.", errors)}");

        return read;
    }

    /// <summary>
    /// The configuration with the kind of every tool written as its name (<c>"Job"</c>, <c>"KnowledgeBase"</c>), however
    /// it was sent: as a number, or in another case. What is saved then reads the same in the API, the builder and git.
    /// A kind that is not known is left as it is, for the check to report.
    /// </summary>
    public static JsonObject WithToolKindNames(JsonObject config)
    {
        if (config?["tools"] is not JsonArray tools)
            return config;

        foreach (var tool in tools.OfType<JsonObject>())
        {
            if (tool["kind"] is not JsonValue kind)
                continue;

            // Enum.TryParse takes a name in any case and a number written as text; IsDefined turns away numbers it does not know.
            AgentToolKind? known = kind.GetValueKind() switch
            {
                JsonValueKind.Number when kind.TryGetValue(out int number) => (AgentToolKind)number,
                JsonValueKind.String when Enum.TryParse(kind.GetValue<string>().Trim(), true, out AgentToolKind named) => named,
                _ => null
            };

            if (known is { } value && Enum.IsDefined(value))
                tool["kind"] = value.ToString();
        }

        return config;
    }
    /// <summary>
    /// The configuration of a node that was saved, or null when it cannot be read any more.
    /// </summary>
    public static AgentStepConfig TryReadConfig(JsonObject config)
    {
        try
        {
            return WithoutNulls(config)?.Deserialize<AgentStepConfig>(_config);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// A copy of the configuration without the properties that are null: a null setting means it is not set, so that
    /// <c>"maxTurns": null</c> or <c>"memory": { "ttlDays": null }</c> gets the default instead of failing to be read.
    /// </summary>
    internal static JsonObject WithoutNulls(JsonObject config)
    {
        if (config == null)
            return null;

        var copy = (JsonObject)config.DeepClone();

        // The settings themselves, not what they hold: a null in an input schema means something.
        Strip(copy);

        foreach (var (name, value) in copy)
        {
            if (string.Equals(name, "memory", StringComparison.OrdinalIgnoreCase) && value is JsonObject memory)
                Strip(memory);
            else if (string.Equals(name, "tools", StringComparison.OrdinalIgnoreCase) && value is JsonArray tools)
                foreach (var tool in tools.OfType<JsonObject>())
                    Strip(tool);
        }

        return copy;

        static void Strip(JsonObject obj)
        {
            foreach (var name in obj.Where(p => p.Value == null || p.Value.GetValueKind() == JsonValueKind.Null).Select(p => p.Key).ToList())
                obj.Remove(name);
        }
    }

    /// <summary>
    /// An iteration as it is stored in its step run.
    /// </summary>
    public static string Serialize(AgentIteration iteration) => JsonSerializer.Serialize(iteration);

    /// <summary>
    /// A stored iteration; null when it cannot be read.
    /// </summary>
    public static AgentIteration ReadIteration(string output)
    {
        try
        {
            return output == null ? null : JsonSerializer.Deserialize<AgentIteration>(output);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The status of the step run of an iteration.
    /// </summary>
    public static WorkflowStepStatus StatusOf(AgentIteration iteration) => iteration.Status switch
    {
        AgentIterationStatus.Done => WorkflowStepStatus.Completed,
        AgentIterationStatus.Failed or AgentIterationStatus.Refused => WorkflowStepStatus.Failed,
        _ => WorkflowStepStatus.Running,
    };

    /// <summary>
    /// The result of an agent that answered: <c>{ "text": … }</c>, and <c>json</c> with the answer when it is JSON.
    /// </summary>
    public static string ResultOf(string text)
    {
        var result = new JsonObject { ["text"] = text };
        var trimmed = text?.Trim();

        if (trimmed is { Length: > 0 } && trimmed[0] is '{' or '[')
        {
            try
            {
                result["json"] = JsonNode.Parse(trimmed);
            }
            catch (JsonException)
            {
                // Not JSON after all.
            }
        }

        return result.ToJsonString();
    }
}
