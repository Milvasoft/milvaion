using Microsoft.EntityFrameworkCore;
using Fulow.Domain.Enums;
using Milvasoft.Core.EntityBases.Concrete.Auditing;
using Milvasoft.Fulow.Sdk.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Fulow.Domain;

/// <summary>
/// An AI provider account of a project. Jobs and the API use it by name.
/// </summary>
/// <remarks>
/// The key is not stored here: <see cref="SecretName"/> names the <see cref="ProjectSecret"/> of the same project that holds it.
/// </remarks>
[Table(TableNames.AiConnections)]
[Index(nameof(ProjectId), nameof(Name), IsUnique = true)]
public class AiConnection : AuditableEntity<Guid>, IProjectScoped
{
    /// <summary>
    /// Id of the owning project. Connection names are unique within a project.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// Name jobs use. Stored lower case, so it is case-insensitive. Cannot change.
    /// </summary>
    [Required]
    [MaxLength(100)]
    public string Name { get; set; }

    /// <summary>
    /// What the connection is for.
    /// </summary>
    [MaxLength(500)]
    public string Description { get; set; }

    /// <summary>
    /// Which API the connection talks to.
    /// </summary>
    public AiConnectionProvider Provider { get; set; }

    /// <summary>
    /// Endpoint override. Required for <see cref="AiConnectionProvider.OpenAICompatible"/>.
    /// </summary>
    [MaxLength(500)]
    public string BaseUrl { get; set; }

    /// <summary>
    /// Model used when the caller names none.
    /// </summary>
    [Required]
    [MaxLength(200)]
    public string DefaultModel { get; set; }

    /// <summary>
    /// Other models offered besides <see cref="DefaultModel"/>.
    /// </summary>
    public List<string> Models { get; set; } = [];

    /// <summary>
    /// Name of the project secret that holds the API key. Empty only for OpenAI-compatible servers without a key.
    /// </summary>
    [MaxLength(100)]
    public string SecretName { get; set; }

    /// <summary>
    /// Price of a million input tokens.
    /// </summary>
    [Precision(18, 6)]
    public decimal? InputPricePerMillion { get; set; }

    /// <summary>
    /// Price of a million output tokens.
    /// </summary>
    [Precision(18, 6)]
    public decimal? OutputPricePerMillion { get; set; }

    /// <summary>
    /// Price of a million input tokens read from the prompt cache. When empty, Anthropic's published share of the input
    /// price is used for Anthropic connections and the full input price for the others.
    /// </summary>
    [Precision(18, 6)]
    public decimal? CachedInputPricePerMillion { get; set; }

    /// <summary>
    /// Price of a million input tokens written to the prompt cache. When empty, Anthropic's published share of the input
    /// price is used for Anthropic connections and the full input price for the others.
    /// </summary>
    [Precision(18, 6)]
    public decimal? CacheWritePricePerMillion { get; set; }

    /// <summary>
    /// A disabled connection is refused wherever it is used.
    /// </summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// Whether the API may call this connection's base URL at a loopback or private address, such as an Ollama server in the
    /// same network. Set by an administrator; cleared when someone else changes where the connection points. Link-local
    /// addresses are never contacted.
    /// </summary>
    public bool AllowPrivateAddress { get; set; }

    /// <summary>Tokens the model reads at once. Null: the value of its model family.</summary>
    public int? ContextWindow { get; set; }

    /// <summary>Tools the assistant offers the model at once. Null: 8 for a small model, 40 otherwise.</summary>
    public int? MaxTools { get; set; }

    /// <summary>
    /// Whether the model is small, so the assistant writes every request out first and offers fewer tools. Null: by its
    /// model family.
    /// </summary>
    public bool? SmallModel { get; set; }

    /// <summary>
    /// Whether tool calls are read from the model's JSON answer instead of the provider's own tool calls, for local models
    /// that cannot call tools. Null: by its model family.
    /// </summary>
    public bool? JsonToolCalls { get; set; }

    /// <summary>
    /// Whether the assistant uses this connection for its quick steps (writing a request out, summarizing a long
    /// conversation) instead of the connection of the conversation, for example a small local model next to a large one.
    /// One connection of a project at most.
    /// </summary>
    public bool UseForQuickSteps { get; set; }

    /// <summary>
    /// Whether this connection is the one picked where the user has not chosen another, for example in the assistant.
    /// One connection of a project at most.
    /// </summary>
    public bool IsDefault { get; set; }
}
