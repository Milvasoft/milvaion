using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Milvaion.Ai;

/// <summary>
/// Registers the AI client and its providers.
/// </summary>
public static class AiServiceCollectionExtensions
{
    /// <summary>
    /// Name of the HTTP client every provider uses. A host can change how it connects, as the API does.
    /// </summary>
    public const string HttpClientName = "MilvaionAi";

    /// <summary>
    /// Registers <see cref="IAiClient"/> with the Anthropic, OpenAI and Gemini providers.
    /// </summary>
    public static IServiceCollection AddMilvaionAi(this IServiceCollection services)
    {
        services.AddHttpClient(HttpClientName, client => client.Timeout = Timeout.InfiniteTimeSpan);

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAiProvider, AnthropicAiProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAiProvider, OpenAiProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAiProvider, GeminiAiProvider>());

        services.TryAddSingleton<IAiClient, AiClient>();

        return services;
    }
}
