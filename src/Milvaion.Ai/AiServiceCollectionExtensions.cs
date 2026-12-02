using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Milvaion.Ai;

/// <summary>
/// Registers the AI client and its providers.
/// </summary>
public static class AiServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IAiClient"/> with the Anthropic, OpenAI and Gemini providers.
    /// </summary>
    public static IServiceCollection AddMilvaionAi(this IServiceCollection services)
    {
        services.AddHttpClient(GeminiAiProvider.HttpClientName, client => client.Timeout = Timeout.InfiniteTimeSpan);

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAiProvider, AnthropicAiProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAiProvider, OpenAiProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAiProvider, GeminiAiProvider>());

        services.TryAddSingleton<IAiClient, AiClient>();

        return services;
    }
}
