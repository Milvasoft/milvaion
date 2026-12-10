namespace Milvasoft.Milvaion.Sdk.Worker.Attributes;

/// <summary>
/// Names the form the dashboard uses to edit this job data. The name is written into the root of the job data JSON schema as
/// <c>"x-milvaion-form": "http-request"</c>. The dashboard has built-in forms for the Milvaion workers (see <see cref="JobDataForms"/>);
/// a name it does not know, or no attribute at all, gets a form generated from the schema. The raw JSON stays available either way.
/// </summary>
/// <param name="name">Form name, one of the <see cref="JobDataForms"/> constants.</param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class JobDataFormAttribute(string name) : Attribute
{
    /// <summary>
    /// Form name, lower-cased.
    /// </summary>
    public string Name { get; } = name?.Trim().ToLowerInvariant();
}

/// <summary>
/// Built-in job data forms of the dashboard.
/// </summary>
public static class JobDataForms
{
    /// <summary>
    /// HTTP request builder: method and URL bar, params, headers, body, auth and settings tabs.
    /// </summary>
    public const string HttpRequest = "http-request";

    /// <summary>
    /// SQL query: connection, query editor, parameters and execution options.
    /// </summary>
    public const string SqlQuery = "sql-query";

    /// <summary>
    /// Command: configured command, its parameters and standard input.
    /// </summary>
    public const string Command = "command";

    /// <summary>
    /// E-mail: recipients, subject, body with preview and attachments.
    /// </summary>
    public const string Email = "email";

    /// <summary>
    /// AI prompt: connection and model, prompts, variables and output options.
    /// </summary>
    public const string AiPrompt = "ai-prompt";
}
