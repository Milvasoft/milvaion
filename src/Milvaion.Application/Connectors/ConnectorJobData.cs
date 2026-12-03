using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Connectors;

/// <summary>
/// Job data of a connector job. Nothing else in the job data is read.
/// </summary>
/// <param name="Connection">Name of the connection.</param>
/// <param name="Action">Name of the action.</param>
/// <param name="Version">Version of the connector, or null for the newest.</param>
/// <param name="Input">Input of the action.</param>
public sealed record ConnectorJobData(string Connection, string Action, int? Version, JsonNode Input)
{
    /// <summary>
    /// Job of the HTTP worker that runs connector actions.
    /// </summary>
    public const string JobName = "HttpRequestSenderJob";

    private const string _connectorProperty = "connector";

    private static readonly JsonNodeOptions _nodeOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// Job data for the action.
    /// </summary>
    public static string Create(string connection, string action, int version, JsonNode input) => new JsonObject
    {
        [_connectorProperty] = new JsonObject { ["connection"] = connection, ["action"] = action, ["version"] = version },
        ["input"] = input?.DeepClone() ?? new JsonObject()
    }.ToJsonString();

    /// <summary>
    /// Reads the job data. Null when it is not that of a connector job.
    /// </summary>
    /// <exception cref="ConnectorException">It is meant to be, but is malformed.</exception>
    public static ConnectorJobData Parse(string jobData)
    {
        // Cheap enough for every dispatch.
        if (string.IsNullOrWhiteSpace(jobData) || !jobData.Contains(_connectorProperty, StringComparison.OrdinalIgnoreCase))
            return null;

        try
        {
            if (JsonNode.Parse(jobData, _nodeOptions) is not JsonObject data || !data.TryGetPropertyValue(_connectorProperty, out var node))
                return null;

            if (node is not JsonObject connector)
                throw new ConnectorException("'connector' must be an object with a connection and an action.");

            var connection = Text(connector, "connection");
            var action = Text(connector, "action");

            if (connection is null || action is null)
                throw new ConnectorException("'connector' must name a connection and an action.");

            int? version = connector["version"] switch
            {
                null => null,
                JsonValue value when value.TryGetValue<int>(out var number) => number,
                _ => throw new ConnectorException("The connector version must be a number.")
            };

            // Read case-sensitively from here on: the names of the input come from the schema.
            var input = data["input"] is { } raw ? JsonNode.Parse(raw.ToJsonString()) : null;

            return new ConnectorJobData(connection.ToLowerInvariant(), action, version, input);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            // Malformed JSON is the worker's to report.
            return null;
        }
    }

    private static string Text(JsonObject obj, string name) => obj[name] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
}
