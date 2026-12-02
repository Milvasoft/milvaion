using System.ComponentModel;

namespace AiWorker.Jobs;

/// <summary>
/// Result of an AI job. Typed so the Workflow Builder can offer its fields as data mapping sources.
/// </summary>
public class AiJobResult
{
    /// <summary>
    /// The model's answer as text.
    /// </summary>
    [Description("The answer as text")]
    public string Text { get; set; }

    /// <summary>
    /// The parsed answer when ResponseFormat is Json, otherwise null. Map a field with a path such as "json.title".
    /// </summary>
    [Description("The parsed JSON answer (ResponseFormat Json only). Map fields with json.<field>")]
    public object Json { get; set; }

    /// <summary>
    /// Provider type that answered: Anthropic, OpenAI or Gemini.
    /// </summary>
    [Description("Provider type that answered")]
    public string Provider { get; set; }

    /// <summary>
    /// Provider configuration alias used.
    /// </summary>
    [Description("Provider configuration alias used")]
    public string ConfigName { get; set; }

    /// <summary>
    /// AI connection used, or null when the worker's own configuration was used.
    /// </summary>
    [Description("AI connection used. Empty when the worker's own configuration was used")]
    public string Connection { get; set; }

    /// <summary>
    /// Model that produced the answer, as the provider reports it.
    /// </summary>
    [Description("Model that answered")]
    public string Model { get; set; }

    /// <summary>
    /// Why generation stopped: "end", "max_tokens" or the provider's own reason.
    /// </summary>
    [Description("Why generation stopped: end, max_tokens or the provider's reason")]
    public string StopReason { get; set; }

    /// <summary>
    /// Input tokens billed.
    /// </summary>
    [Description("Input tokens")]
    public long? InputTokens { get; set; }

    /// <summary>
    /// Output tokens billed.
    /// </summary>
    [Description("Output tokens")]
    public long? OutputTokens { get; set; }

    /// <summary>
    /// Time spent waiting for the provider.
    /// </summary>
    [Description("Provider call duration in milliseconds")]
    public long DurationMs { get; set; }
}
