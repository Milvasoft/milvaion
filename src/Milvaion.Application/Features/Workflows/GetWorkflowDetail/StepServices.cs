using Milvaion.Application.Connectors;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Features.Workflows.GetWorkflowDetail;

/// <summary>
/// Which outside service a step's job talks to, so the canvas can show the service's logo on the node.
/// </summary>
public static class StepServices
{
    private const string _emailJob = "SendEmailJob";

    /// <summary>Whether the job data sends through a connector connection.</summary>
    public static bool UsesConnector(string jobData) => !string.IsNullOrEmpty(jobData) && jobData.Contains("connector", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The service of a job: the connector key of its connection, gmail, outlook or email for the e-mail worker, or null.
    /// </summary>
    /// <param name="jobNameInWorker">The job type on the worker.</param>
    /// <param name="jobData">The job's data.</param>
    /// <param name="connectorByConnection">Connector key by connection name, or null when no step uses a connector.</param>
    public static string Of(string jobNameInWorker, string jobData, IReadOnlyDictionary<string, string> connectorByConnection)
    {
        if (string.Equals(jobNameInWorker, _emailJob, StringComparison.Ordinal))
            return EmailService(jobData);

        if (connectorByConnection == null || !UsesConnector(jobData))
            return null;

        try
        {
            var connection = ConnectorJobData.Parse(jobData)?.Connection;

            return connection != null && connectorByConnection.TryGetValue(connection, out var key) ? key : null;
        }
        catch (Exception ex) when (ex is ConnectorException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    // The SMTP configuration a mail goes through names the provider well enough: "gmail", "outlook-sales".
    private static string EmailService(string jobData)
    {
        string configName = null;

        try
        {
            if (!string.IsNullOrWhiteSpace(jobData) && JsonNode.Parse(jobData) is JsonObject data)
                configName = (data["configName"] ?? data["ConfigName"]) is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        }
        catch (System.Text.Json.JsonException)
        {
            // Not JSON yet (a draft); a plain mail icon.
        }

        if (configName?.Contains("gmail", StringComparison.OrdinalIgnoreCase) == true || configName?.Contains("google", StringComparison.OrdinalIgnoreCase) == true)
            return "gmail";

        if (configName?.Contains("outlook", StringComparison.OrdinalIgnoreCase) == true || configName?.Contains("office365", StringComparison.OrdinalIgnoreCase) == true)
            return "outlook";

        return "email";
    }
}
