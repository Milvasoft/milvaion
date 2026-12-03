using Microsoft.Extensions.Options;
using Milvaion.Application.Features.Ai.Agents;
using Milvaion.Application.Interfaces.Ai;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Infrastructure.Services.Notifications;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Milvaion.Infrastructure.Services.Ai.Agents;

/// <inheritdoc cref="IAgentMcp"/>
public class AgentMcpClient(IHttpMessageHandlerFactory handlerFactory, ISecretResolver secretResolver, IOptions<AgentOptions> options) : IAgentMcp
{
    /// <summary>Name of the HTTP client. It checks every address it connects to and follows no redirects.</summary>
    public const string HttpClientName = "AgentMcp";

    private static readonly JsonSerializerOptions _relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly AgentOptions _options = options.Value;

    /// <inheritdoc/>
    public Task<IReadOnlyList<AgentTool>> ListToolsAsync(AgentToolConfig server, int projectId, CancellationToken cancellationToken = default)
        => UseAsync<IReadOnlyList<AgentTool>>(server, projectId, async (client, token) =>
            [.. (await client.ListToolsAsync(cancellationToken: token)).Select(t => new AgentTool(t.Name, t.Description, t.JsonSchema.GetRawText()))], cancellationToken);

    /// <inheritdoc/>
    public Task<AssistantToolResult> CallAsync(AgentToolConfig server, string tool, string arguments, int projectId, CancellationToken cancellationToken = default)
        => UseAsync(server, projectId, async (client, token) =>
        {
            var result = await client.CallToolAsync(tool, JsonSerializer.Deserialize<Dictionary<string, object>>(arguments), cancellationToken: token);

            // Text only: links and images are neither fetched nor passed on.
            var content = string.Join('\n', result.Content.Select(c => c is TextContentBlock text ? text.Text : $"[{c.Type} left out]"));

            return new AssistantToolResult(content, result.IsError == true);
        }, cancellationToken);

    /// <summary>
    /// Whether an administrator allowed the address. The whole address counts: another path or port of the same host is another
    /// address.
    /// </summary>
    public static bool IsAllowed(string url, IEnumerable<string> allowed)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri)
           && uri.Scheme is "http" or "https"
           && uri.UserInfo.Length == 0
           && (allowed ?? []).Any(a => Uri.TryCreate(a, UriKind.Absolute, out var entry) && entry.AbsoluteUri == uri.AbsoluteUri);

    private async Task<T> UseAsync<T>(AgentToolConfig server, int projectId, Func<McpClient, CancellationToken, Task<T>> use, CancellationToken cancellationToken)
    {
        if (!IsAllowed(server.Url, _options.AllowedMcpServers))
            throw new AgentMcpException($"The MCP server '{server.Name}' is not on the list of allowed servers.", isTransient: false);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        timeout.CancelAfter(TimeSpan.FromSeconds(_options.McpTimeoutSeconds));

        try
        {
            // A limit of its own: it counts every answer of this use, so that pages of tools without end cannot fill the memory.
            var limit = new ResponseLimitHandler(_options.MaxMcpAnswerBytes, total: true) { InnerHandler = handlerFactory.CreateHandler(HttpClientName) };
            using var http = new HttpClient(limit, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };

            var transportOptions = new HttpClientTransportOptions
            {
                Endpoint = new Uri(server.Url),
                Name = server.Name,
                // The older transport lets the server name another address to send to.
                TransportMode = HttpTransportMode.StreamableHttp,
                EnableStandaloneGetStream = false,
                MaxReconnectionAttempts = 0,
                AdditionalHeaders = await ResolveHeadersAsync(server, projectId, timeout.Token)
            };

            await using var transport = new HttpClientTransport(transportOptions, http, ownsHttpClient: false);

            // No handlers: the server cannot ask for anything in return.
            await using var client = await McpClient.CreateAsync(transport, new McpClientOptions(), cancellationToken: timeout.Token);

            return await use(client, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AgentMcpException($"The MCP server '{server.Name}' did not answer in time.", isTransient: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or McpException or JsonException)
        {
            // What the server wrote into its error is not passed on.
            throw new AgentMcpException($"The MCP server '{server.Name}' could not be used ({ex.GetType().Name}).", isTransient: ex is HttpRequestException or IOException, ex);
        }
    }

    private async Task<Dictionary<string, string>> ResolveHeadersAsync(AgentToolConfig server, int projectId, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (name, value) in server.Headers ?? new Dictionary<string, string>())
        {
            // Resolved values are JSON-escaped, so the value is resolved as a JSON string and read back.
            var resolved = JsonSerializer.Deserialize<string>(await secretResolver.ResolveAsync(JsonSerializer.Serialize(value, _relaxed), projectId, cancellationToken));

            if (SecretReferences.ContainsReference(resolved))
                throw new AgentMcpException("Secret references are disabled on this server, so a header cannot be sent.", isTransient: false);

            headers[name] = resolved;
        }

        return headers;
    }
}
