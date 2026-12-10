using Milvasoft.Milvaion.Sdk.Worker.Attributes;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace AiWorker.Jobs;

/// <summary>
/// Job data for a single AI prompt.
/// </summary>
[JobDataForm(JobDataForms.AiPrompt)]
public class AiJobData
{
    /// <summary>
    /// Configuration key for dynamic enum values (provider config names).
    /// </summary>
    public const string ProvidersKey = "AiConfig:Providers";

    /// <summary>
    /// Dynamic enum key for the model choices (every configuration's DefaultModel and Models).
    /// </summary>
    public const string ModelsKey = "AiConfig:Models";

    /// <summary>
    /// Name of an AI connection of the job's project (the dashboard's AI Connections page). Without such a connection the
    /// worker's AiConfig:Providers entry of that name is used. Wins over ConfigName.
    /// </summary>
    [Description("AI connection from the dashboard's AI Connections page. Falls back to the worker configuration of that name")]
    public string Connection { get; set; }

    /// <summary>
    /// Provider configuration alias from the worker's AiConfig:Providers. Uses the default when empty.
    /// </summary>
    [Description("AI provider configuration (configured in the worker's appsettings.json)")]
    [DynamicEnum(ProvidersKey)]
    public string ConfigName { get; set; }

    /// <summary>
    /// Model name. Uses the configuration's DefaultModel when empty. When ConfigName is empty, the configuration that lists
    /// this model is used.
    /// </summary>
    [Description("Model. Pick from the configured models or type any model the provider accepts. Empty uses the provider's default model")]
    [DynamicEnum(ModelsKey)]
    public string Model { get; set; }

    /// <summary>
    /// System prompt (instructions). Supports {{variable}} placeholders.
    /// </summary>
    [Description("System prompt / instructions. Supports {{variable}} placeholders")]
    [CodeEditor(EditorKinds.Markdown)]
    public string SystemPrompt { get; set; }

    /// <summary>
    /// User prompt. Supports {{variable}} placeholders.
    /// </summary>
    [Required]
    [Description("Prompt. Supports {{variable}} placeholders filled from Variables")]
    [CodeEditor(EditorKinds.Markdown)]
    public string Prompt { get; set; }

    /// <summary>
    /// Values for {{name}} placeholders in Prompt and SystemPrompt. In a workflow, map a previous step's output here,
    /// for example "stepId:body" -> "variables.input".
    /// </summary>
    [Description("Values for {{name}} placeholders. Workflow data mappings can fill these from earlier steps")]
    public Dictionary<string, object> Variables { get; set; }

    /// <summary>
    /// Whether the answer is free text or a JSON object.
    /// </summary>
    [DefaultValue(AiResponseFormat.Text)]
    [Description("Text returns the answer as is. Json asks for a JSON object and returns it parsed under 'json'")]
    public AiResponseFormat ResponseFormat { get; set; } = AiResponseFormat.Text;

    /// <summary>
    /// Maximum output tokens.
    /// </summary>
    [DefaultValue(4096)]
    [Range(1, 128000)]
    [Description("Maximum number of output tokens")]
    public int MaxTokens { get; set; } = 4096;

    /// <summary>
    /// Sampling temperature. Applies to OpenAI and Gemini; current Claude models do not accept it and ignore it here.
    /// </summary>
    [Description("Sampling temperature (OpenAI and Gemini only)")]
    public double? Temperature { get; set; }

    /// <summary>
    /// Reasoning effort: low, medium, high, xhigh or max. Claude uses it as its effort level, OpenAI reasoning models as
    /// reasoning effort. Empty uses the provider default.
    /// </summary>
    [Description("Reasoning effort: low, medium, high (Claude also xhigh, max). Empty uses the default")]
    public string Effort { get; set; }

    /// <summary>
    /// API key that overrides the worker configuration's key. Use a secret reference such as {{secret:openai-key}}, never a
    /// plain key: job data is stored and shown on the dashboard.
    /// </summary>
    [Description("Optional API key override. Use a secret reference like {{secret:my-ai-key}}")]
    public string ApiKey { get; set; }
}

/// <summary>
/// Output shape of an AI job. Accepted as a name (<c>"Json"</c>, as the dashboard drop-down writes it) or a number.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<AiResponseFormat>))]
public enum AiResponseFormat
{
    /// <summary>Free text.</summary>
    Text,

    /// <summary>A JSON object, parsed and returned under "json".</summary>
    Json
}
