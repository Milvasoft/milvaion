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
            read = config?.Deserialize<AgentStepConfig>(_config);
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
    /// The configuration of a node that was saved, or null when it cannot be read any more.
    /// </summary>
    public static AgentStepConfig TryReadConfig(JsonObject config)
    {
        try
        {
            return config?.Deserialize<AgentStepConfig>(_config);
        }
        catch (JsonException)
        {
            return null;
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
