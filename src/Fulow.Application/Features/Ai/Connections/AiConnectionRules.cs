using FluentValidation;
using Fulow.Application.Features.Secrets;

namespace Fulow.Application.Features.Ai.Connections;

/// <summary>
/// The fields of a connection that can be set on create and changed later.
/// </summary>
public abstract record AiConnectionFields
{
    /// <summary>What the connection is for.</summary>
    public string Description { get; set; }

    /// <summary>Which API the connection talks to.</summary>
    public AiConnectionProvider Provider { get; set; }

    /// <summary>Endpoint override. Required for OpenAI-compatible servers.</summary>
    public string BaseUrl { get; set; }

    /// <summary>Model used when the caller names none.</summary>
    public string DefaultModel { get; set; }

    /// <summary>Other models offered.</summary>
    public List<string> Models { get; set; } = [];

    /// <summary>Name of the secret of this project that holds the API key.</summary>
    public string SecretName { get; set; }

    /// <summary>Price of a million input tokens.</summary>
    public decimal? InputPricePerMillion { get; set; }

    /// <summary>Price of a million output tokens.</summary>
    public decimal? OutputPricePerMillion { get; set; }

    /// <summary>Price of a million input tokens read from the prompt cache; a default applies when empty.</summary>
    public decimal? CachedInputPricePerMillion { get; set; }

    /// <summary>Price of a million input tokens written to the prompt cache; a default applies when empty.</summary>
    public decimal? CacheWritePricePerMillion { get; set; }

    /// <summary>Whether the connection can be used.</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>Whether the base URL may be at a private address. Administrators only.</summary>
    public bool AllowPrivateAddress { get; set; }

    /// <summary>Tokens the model reads at once; empty for its family's value.</summary>
    public int? ContextWindow { get; set; }

    /// <summary>Tools offered at once; empty for 8 (small model) or 40.</summary>
    public int? MaxTools { get; set; }

    /// <summary>Whether the model is small; empty to decide by its family.</summary>
    public bool? SmallModel { get; set; }

    /// <summary>Whether tool calls are read from JSON answers; empty to decide by its family.</summary>
    public bool? JsonToolCalls { get; set; }

    /// <summary>Whether the assistant uses this connection for its quick steps.</summary>
    public bool UseForQuickSteps { get; set; }

    /// <summary>
    /// Sets <see cref="AiConnection.AllowPrivateAddress"/>, or tells why not: only an administrator can turn it on, and it
    /// does not survive a change of where the connection points made by someone else.
    /// </summary>
    internal string ApplyPrivateAddress(AiConnection connection, bool isNew, bool isAdministrator)
    {
        var pointsElsewhere = !isNew && (Provider != connection.Provider || NullIfBlank(BaseUrl) != NullIfBlank(connection.BaseUrl));
        var wanted = AllowPrivateAddress && (isAdministrator || (connection.AllowPrivateAddress && !pointsElsewhere));

        if (AllowPrivateAddress && !wanted && (isNew || !connection.AllowPrivateAddress))
            return AiConnectionSecretAccess.PrivateAddressMessage;

        connection.AllowPrivateAddress = wanted;

        return null;
    }

    internal string NormalizedSecretName => NullIfBlank(SecretName)?.ToLowerInvariant();

    /// <summary>
    /// Whether these fields send another secret than <paramref name="connection"/> does, or send it elsewhere.
    /// </summary>
    public bool ChangesSecretTarget(AiConnection connection) => Provider != connection.Provider
                                                                || NullIfBlank(BaseUrl) != NullIfBlank(connection.BaseUrl)
                                                                || NormalizedSecretName != NullIfBlank(connection.SecretName)?.ToLowerInvariant();

    /// <summary>
    /// Writes the fields to <paramref name="connection"/>.
    /// </summary>
    public void ApplyTo(AiConnection connection)
    {
        connection.Description = NullIfBlank(Description);
        connection.Provider = Provider;
        connection.BaseUrl = NullIfBlank(BaseUrl);
        connection.DefaultModel = DefaultModel.Trim();
        connection.Models = [.. (Models ?? []).Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)];
        connection.SecretName = NormalizedSecretName;
        connection.InputPricePerMillion = InputPricePerMillion;
        connection.OutputPricePerMillion = OutputPricePerMillion;
        connection.CachedInputPricePerMillion = CachedInputPricePerMillion;
        connection.CacheWritePricePerMillion = CacheWritePricePerMillion;
        connection.IsEnabled = IsEnabled;
        connection.ContextWindow = ContextWindow;
        connection.MaxTools = MaxTools;
        connection.SmallModel = SmallModel;
        connection.JsonToolCalls = JsonToolCalls;
        connection.UseForQuickSteps = UseForQuickSteps;
    }

    /// <summary>One connection of a project is used for quick steps: marking this one unmarks the others.</summary>
    internal static async Task KeepQuickStepsUniqueAsync(IFulowRepositoryBase<AiConnection> repository, AiConnection connection, CancellationToken cancellationToken)
    {
        if (!connection.UseForQuickSteps)
            return;

        foreach (var other in await repository.GetAllAsync<AiConnection>(condition: c => c.UseForQuickSteps && c.Id != connection.Id, projection: null, cancellationToken: cancellationToken))
        {
            other.UseForQuickSteps = false;
            await repository.UpdateAsync(other, cancellationToken);
        }
    }

    private static string NullIfBlank(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>
/// Validations shared by create and update.
/// </summary>
public abstract class AiConnectionFieldsValidator<T> : AbstractValidator<T> where T : AiConnectionFields
{
    ///<inheritdoc cref="AiConnectionFieldsValidator{T}"/>
    protected AiConnectionFieldsValidator()
    {
        RuleFor(c => c.Description).MaximumLength(500).WithMessage("Description must be at most 500 characters.");
        RuleFor(c => c.Provider).IsInEnum().WithMessage("Provider is not valid.");

        RuleFor(c => c.BaseUrl).MaximumLength(500).WithMessage("Base URL must be at most 500 characters.");
        RuleFor(c => c.BaseUrl).Must(IsHttpUrl).When(c => !string.IsNullOrWhiteSpace(c.BaseUrl))
                               .WithMessage("Base URL must be an absolute http or https address without a user name or password.");

        RuleFor(c => c.BaseUrl).NotEmpty().When(c => c.Provider == AiConnectionProvider.OpenAICompatible)
                               .WithMessage("Base URL is required for an OpenAI-compatible connection.");

        RuleFor(c => c.DefaultModel).NotEmpty().WithMessage("Default model is required.")
                                    .MaximumLength(200).WithMessage("Default model must be at most 200 characters.");

        RuleFor(c => c.ContextWindow).InclusiveBetween(1_000, 10_000_000).When(c => c.ContextWindow != null).WithMessage("Context window must be between 1,000 and 10,000,000 tokens.");
        RuleFor(c => c.MaxTools).InclusiveBetween(1, 200).When(c => c.MaxTools != null).WithMessage("Tools at once must be between 1 and 200.");

        RuleFor(c => c.Models).Must(m => m == null || m.Count <= 100).WithMessage("At most 100 models can be listed.");
        RuleForEach(c => c.Models).MaximumLength(200).WithMessage("A model name must be at most 200 characters.");

        RuleFor(c => c.SecretName).NotEmpty().When(c => c.Provider != AiConnectionProvider.OpenAICompatible)
                                  .WithMessage("Secret name is required: the API key is kept in a secret of this project.");

        RuleFor(c => c.SecretName).Must(n => SecretRules.NamePattern().IsMatch(n.Trim())).When(c => !string.IsNullOrWhiteSpace(c.SecretName))
                                  .WithMessage("Secret name is not valid. Write the name of a secret, not the key itself.");

        RuleFor(c => c.InputPricePerMillion).GreaterThanOrEqualTo(0).WithMessage("Prices cannot be negative.");
        RuleFor(c => c.OutputPricePerMillion).GreaterThanOrEqualTo(0).WithMessage("Prices cannot be negative.");
        RuleFor(c => c.CachedInputPricePerMillion).GreaterThanOrEqualTo(0).WithMessage("Prices cannot be negative.");
        RuleFor(c => c.CacheWritePricePerMillion).GreaterThanOrEqualTo(0).WithMessage("Prices cannot be negative.");
    }

    private static bool IsHttpUrl(string url) => Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
                                                 && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                                                 && string.IsNullOrEmpty(uri.UserInfo);
}
