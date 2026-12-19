using Milvasoft.Attributes.Annotations;
using System.Linq.Expressions;
using System.Text.Json.Serialization;

namespace Fulow.Application.Dtos.AiConnectionDtos;

/// <summary>
/// An AI connection as listed. Holds the name of the secret, never the key.
/// </summary>
[Translate]
public class AiConnectionListDto : FulowBaseDto<Guid>
{
    /// <summary>
    /// Name jobs use.
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// What the connection is for.
    /// </summary>
    public string Description { get; set; }

    /// <summary>
    /// Which API the connection talks to.
    /// </summary>
    public AiConnectionProvider Provider { get; set; }

    /// <summary>
    /// Endpoint override.
    /// </summary>
    public string BaseUrl { get; set; }

    /// <summary>
    /// Model used when the caller names none.
    /// </summary>
    public string DefaultModel { get; set; }

    /// <summary>
    /// Other models offered.
    /// </summary>
    public List<string> Models { get; set; }

    /// <summary>
    /// Name of the project secret that holds the API key.
    /// </summary>
    public string SecretName { get; set; }

    /// <summary>
    /// Price of a million input tokens.
    /// </summary>
    public decimal? InputPricePerMillion { get; set; }

    /// <summary>
    /// Price of a million output tokens.
    /// </summary>
    public decimal? OutputPricePerMillion { get; set; }

    /// <summary>
    /// Price of a million input tokens read from the prompt cache; Anthropic's share or the input price when empty.
    /// </summary>
    public decimal? CachedInputPricePerMillion { get; set; }

    /// <summary>
    /// Price of a million input tokens written to the prompt cache; Anthropic's share or the input price when empty.
    /// </summary>
    public decimal? CacheWritePricePerMillion { get; set; }

    /// <summary>
    /// Whether the connection can be used.
    /// </summary>
    public bool IsEnabled { get; set; }

    /// <summary>
    /// Whether the base URL may be at a private address.
    /// </summary>
    public bool AllowPrivateAddress { get; set; }

    /// <summary>Context window override; null for the family's value.</summary>
    public int? ContextWindow { get; set; }

    /// <summary>Tools-at-once override.</summary>
    public int? MaxTools { get; set; }

    /// <summary>Small-model override.</summary>
    public bool? SmallModel { get; set; }

    /// <summary>JSON tool call override.</summary>
    public bool? JsonToolCalls { get; set; }

    /// <summary>Whether the assistant uses this connection for its quick steps.</summary>
    public bool UseForQuickSteps { get; set; }

    /// <summary>Whether it is the project's default connection.</summary>
    public bool IsDefault { get; set; }

    /// <summary>What the default model can do, with the overrides applied.</summary>
    public AiModelProfileDto Profile { get; set; }

    /// <summary>
    /// Who created and last changed the connection, and when.
    /// </summary>
    public AuditDto<Guid> AuditInfo { get; set; }

    /// <summary>
    /// Projection from the entity.
    /// </summary>
    [JsonIgnore]
    [ExcludeFromMetadata]
    public static Expression<Func<AiConnection, AiConnectionListDto>> Projection { get; } = c => new AiConnectionListDto
    {
        Id = c.Id,
        Name = c.Name,
        Description = c.Description,
        Provider = c.Provider,
        BaseUrl = c.BaseUrl,
        DefaultModel = c.DefaultModel,
        Models = c.Models,
        SecretName = c.SecretName,
        InputPricePerMillion = c.InputPricePerMillion,
        OutputPricePerMillion = c.OutputPricePerMillion,
        CachedInputPricePerMillion = c.CachedInputPricePerMillion,
        CacheWritePricePerMillion = c.CacheWritePricePerMillion,
        IsEnabled = c.IsEnabled,
        AllowPrivateAddress = c.AllowPrivateAddress,
        ContextWindow = c.ContextWindow,
        MaxTools = c.MaxTools,
        SmallModel = c.SmallModel,
        JsonToolCalls = c.JsonToolCalls,
        UseForQuickSteps = c.UseForQuickSteps,
        IsDefault = c.IsDefault,
        AuditInfo = new AuditDto<Guid>(c)
    };
}

/// <summary>
/// What the caller may change on the connections page.
/// </summary>
public class AiConnectionSettingsDto
{
    /// <summary>
    /// Whether the caller may create connections and change their provider, base URL and secret.
    /// </summary>
    public bool CanChooseSecretTarget { get; set; }

    /// <summary>
    /// Whether the user may let a connection use a private address: administrators only.
    /// </summary>
    public bool CanAllowPrivateAddress { get; set; }
}

/// <summary>
/// Outcome of a connection test.
/// </summary>
public class AiConnectionTestResultDto
{
    /// <summary>
    /// Whether the provider answered.
    /// </summary>
    public bool Succeeded { get; set; }

    /// <summary>
    /// What went wrong. Empty when the test succeeded.
    /// </summary>
    public string Error { get; set; }

    /// <summary>
    /// Model that answered.
    /// </summary>
    public string Model { get; set; }

    /// <summary>
    /// Time the provider took.
    /// </summary>
    public long DurationMs { get; set; }

    /// <summary>
    /// Input tokens the test used.
    /// </summary>
    public long? InputTokens { get; set; }

    /// <summary>
    /// Output tokens the test used.
    /// </summary>
    public long? OutputTokens { get; set; }

    /// <summary>Whether the model called a test tool through the provider's own tool calls. Null when the test failed.</summary>
    public bool? NativeTools { get; set; }

    /// <summary>Whether it called the tool through a JSON answer; only tried when native calls failed.</summary>
    public bool? JsonTools { get; set; }

    /// <summary>What the default model can do, as the connection is set now.</summary>
    public AiModelProfileDto Profile { get; set; }
}

/// <summary>What a model can do, as the assistant plans for it.</summary>
public record AiModelProfileDto(int ContextWindow, int MaxTools, bool JsonToolCalls, bool SmallModel, string Family)
{
    /// <summary>The DTO of a profile.</summary>
    public static AiModelProfileDto From(Fulow.Ai.AiModelProfile profile)
        => new(profile.ContextWindow, profile.MaxTools, profile.ToolCalling == Fulow.Ai.AiToolCalling.Json, profile.Tier == Fulow.Ai.AiModelTier.Small, profile.Family);
}
