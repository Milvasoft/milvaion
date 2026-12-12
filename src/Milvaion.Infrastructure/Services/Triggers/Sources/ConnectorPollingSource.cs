using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Milvaion.Application.Connectors;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Domain;
using Milvaion.Infrastructure.Persistence.Context;
using Milvaion.Infrastructure.Services.Connectors;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Infrastructure.Services.Triggers.Sources;

/// <summary>
/// Calls the listing action of a connector polling trigger from the API and returns the items of the answer.
/// </summary>
/// <remarks>
/// The request is the one a connector job would send (<see cref="ConnectorRequestBuilder"/>), with the connection's
/// secrets put in here instead of on a worker. It goes through the guarded client of the HTTP source: no link-local or
/// (unless allowed) private address, no redirects, a size limit on the answer.
/// </remarks>
public sealed class ConnectorPollingSource(IServiceScopeFactory scopeFactory,
                                           ISecretResolver secretResolver,
                                           IHttpClientFactory httpClientFactory,
                                           IOptions<EventTriggerOptions> options,
                                           IConnectorOAuthService oauthService = null)
{
    /// <summary>
    /// One item of the answer.
    /// </summary>
    /// <param name="Id">Its id, which makes it the same item next time.</param>
    /// <param name="Event">The event of its run: <c>{ item, connection, action }</c>.</param>
    public sealed record Item(string Id, JsonObject Event);

    /// <summary>
    /// Calls the action.
    /// </summary>
    /// <returns>The items, in the order of the answer.</returns>
    /// <exception cref="EventTriggerException">The connection, the action or the answer cannot be used.</exception>
    public async Task<List<Item>> ListAsync(WorkflowTrigger trigger, ConnectorProbeConfig config, CancellationToken cancellationToken)
    {
        var (connection, connector, plan) = await LoadAsync(trigger.ProjectId, config, cancellationToken);

        var action = connector.Actions.Find(a => a.Name == plan.Action)
                     ?? throw new EventTriggerException($"The connector '{connector.Key}' has no action '{plan.Action}'.");

        var request = await BuildAsync(connection, connector, action, plan.Input, cancellationToken);

        var body = await SendAsync(trigger.ProjectId, request, config.TimeoutSeconds, allowEmpty: false, cancellationToken);

        return ItemsOf(body, plan.ItemsPath, plan.IdPath, connection.Name, action.Name);
    }

    /// <summary>
    /// Calls one action of a connection of the project from the API and returns the JSON of the answer. Used where the
    /// API itself talks to a service (the Jira issues of failed executions), with the same request and guarded client as a
    /// polling check.
    /// </summary>
    /// <exception cref="EventTriggerException">The connection or the action cannot be used, or the service refused.</exception>
    public async Task<JsonNode> CallAsync(int projectId, Guid connectionId, string actionName, JsonObject input, int timeoutSeconds, CancellationToken cancellationToken)
    {
        ConnectorConnection connection;
        ConnectorDefinition connector;

        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

            connection = await dbContext.ConnectorConnections.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName])
                                                             .AsNoTracking()
                                                             .FirstOrDefaultAsync(c => c.ProjectId == projectId && c.Id == connectionId, cancellationToken)
                         ?? throw new EventTriggerException("The connector connection no longer exists.");

            if (!connection.IsEnabled)
                throw new EventTriggerException($"The connector connection '{connection.Name}' is disabled.");

            connector = await ConnectorJobExpander.FindAsync(dbContext, projectId, connection.ConnectorKey, null, cancellationToken)
                        ?? throw new EventTriggerException($"The connector '{connection.ConnectorKey}' does not exist.");
        }

        var action = connector.Actions.Find(a => a.Name == actionName)
                     ?? throw new EventTriggerException($"The connector '{connector.Key}' has no action '{actionName}'.");

        return await SendAsync(projectId, await BuildAsync(connection, connector, action, input, cancellationToken), timeoutSeconds, allowEmpty: true, cancellationToken);
    }

    private async Task<JsonObject> BuildAsync(ConnectorConnection connection, ConnectorDefinition connector, ConnectorAction action, JsonObject input, CancellationToken cancellationToken)
    {
        try
        {
            var settings = connection.ToSettings();
            string accessToken = null;

            if (ConnectorRequestBuilder.AuthOf(connector, settings) is { } auth)
            {
                if (auth.Type is ConnectorAuthType.ClientCredentials or ConnectorAuthType.RefreshToken)
                    throw new ConnectorException("The API cannot use a connection whose token the worker gets; use a token, a key or a sign-in.");

                if (auth.Type == ConnectorAuthType.OAuth2)
                    accessToken = await (oauthService ?? throw new ConnectorException("This server cannot sign connections in.")).GetAccessTokenAsync(connection, auth, cancellationToken);
            }

            return JsonNode.Parse(ConnectorRequestBuilder.Build(connector, action, settings, input, withRetry: false, accessToken: accessToken))!.AsObject();
        }
        catch (ConnectorException ex)
        {
            throw new EventTriggerException(ex.Message);
        }
    }

    /// <summary>
    /// The items of an answer, with their ids. Items without an id are left out.
    /// </summary>
    /// <exception cref="EventTriggerException">There is no list where the items should be.</exception>
    public static List<Item> ItemsOf(JsonNode body, string itemsPath, string idPath, string connection, string action)
    {
        var list = ConnectorProbeConfig.At(body, itemsPath);

        // An empty list is often left out of the answer.
        if (list == null)
            return [];

        if (list is not JsonArray array)
            throw new EventTriggerException($"The answer has no list at '{itemsPath ?? "$"}'.");

        var items = new List<Item>();

        foreach (var node in array)
        {
            var id = ConnectorProbeConfig.At(node, idPath) is JsonValue value ? (value.TryGetValue<string>(out var text) ? text : value.ToJsonString()) : null;

            if (string.IsNullOrEmpty(id))
                continue;

            items.Add(new Item(id.Length <= 200 ? id : EventTriggerExpressions.Key("id", id), new JsonObject
            {
                ["item"] = node?.DeepClone(),
                ["connection"] = connection,
                ["action"] = action,
            }));
        }

        return items;
    }

    private sealed record Plan(string Action, JsonObject Input, string ItemsPath, string IdPath);

    private async Task<(ConnectorConnection Connection, ConnectorDefinition Connector, Plan Plan)> LoadAsync(int projectId, ConnectorProbeConfig config, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        var connection = await dbContext.ConnectorConnections.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName])
                                                             .AsNoTracking()
                                                             .FirstOrDefaultAsync(c => c.ProjectId == projectId && c.Name == config.Connection, cancellationToken)
                         ?? throw new EventTriggerException($"This project has no connector connection named '{config.Connection}'.");

        if (!connection.IsEnabled)
            throw new EventTriggerException($"The connector connection '{connection.Name}' is disabled.");

        var connector = await ConnectorJobExpander.FindAsync(dbContext, projectId, connection.ConnectorKey, null, cancellationToken)
                        ?? throw new EventTriggerException($"The connector '{connection.ConnectorKey}' does not exist.");

        if (config.Trigger == null)
            return (connection, connector, new Plan(config.Action, config.Input ?? [], config.ItemsPath, config.IdPath));

        var trigger = connector.Triggers.Find(t => t.Name == config.Trigger)
                      ?? throw new EventTriggerException($"The connector '{connector.Key}' has no trigger '{config.Trigger}'.");

        var input = trigger.Input?.DeepClone().AsObject() ?? [];

        foreach (var (name, value) in config.Input ?? [])
            input[name] = value?.DeepClone();

        return (connection, connector, new Plan(trigger.Action, input, config.ItemsPath ?? trigger.ItemsPath, config.IdPath ?? trigger.IdPath ?? "id"));
    }

    private async Task<JsonNode> SendAsync(int projectId, JsonObject data, int timeoutSeconds, bool allowEmpty, CancellationToken cancellationToken)
    {
        // Secrets go into the copy that is sent, value by value, so a value cannot change the shape of the request.
        await ResolveAsync(data, projectId, cancellationToken);

        var url = Text(data["url"]) ?? throw new EventTriggerException("The request has no address.");
        var query = (data["queryParameters"] as JsonObject)?.Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(Text(p.Value) ?? string.Empty)}").ToList() ?? [];
        var auth = data["authentication"] as JsonObject;

        if (Text(auth?["type"]) == "ApiKey" && Text(auth["keyLocation"]) == "Query")
            query.Add($"{Uri.EscapeDataString(Text(auth["keyName"]) ?? "api_key")}={Uri.EscapeDataString(Text(auth["credential"]) ?? string.Empty)}");

        if (query.Count > 0)
            url += (url.Contains('?') ? "&" : "?") + string.Join('&', query);

        using var request = new HttpRequestMessage(new HttpMethod(Text(data["method"]) ?? "GET"), url);

        if (data["body"] is JsonObject requestBody)
        {
            request.Content = Text(requestBody["type"]) == "FormUrlEncoded"
                ? new FormUrlEncodedContent((requestBody["formData"] as JsonObject ?? []).Select(f => new KeyValuePair<string, string>(f.Key, Text(f.Value) ?? string.Empty)))
                : new StringContent(requestBody["content"]?.ToJsonString() ?? "null", Encoding.UTF8, "application/json");
        }

        foreach (var (name, value) in data["headers"] as JsonObject ?? [])
        {
            if (!request.Headers.TryAddWithoutValidation(name, Text(value)) && request.Content != null)
            {
                request.Content.Headers.Remove(name);
                request.Content.Headers.TryAddWithoutValidation(name, Text(value));
            }
        }

        switch (Text(auth?["type"]))
        {
            case "Bearer":
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Text(auth["credential"]));
                break;

            case "Basic":
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Text(auth["credential"])}:{Text(auth["secret"])}")));
                break;

            case "ApiKey" when Text(auth["keyLocation"]) is null or "Header":
                request.Headers.TryAddWithoutValidation(Text(auth["keyName"]) ?? "X-API-Key", Text(auth["credential"]));
                break;
        }

        request.Headers.Accept.ParseAdd("application/json");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        try
        {
            using var response = await httpClientFactory.CreateClient(HttpPollingSource.ClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

            var text = await ReadAsync(response.Content, options.Value.MaxResponseBytes, timeout.Token);
            JsonNode body;

            try
            {
                body = string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
            }
            catch (JsonException)
            {
                body = null;
            }

            if (!response.IsSuccessStatusCode)
                throw new EventTriggerException($"The service answered with status {(int)response.StatusCode}{(MessageOf(body) is { } message ? $": {message}" : ".")}");

            // A transition or an assignment answers 204 with no body.
            if (body == null && allowEmpty && string.IsNullOrWhiteSpace(text))
                return null;

            return body ?? throw new EventTriggerException("The answer is not JSON.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new EventTriggerException($"The service did not answer within {timeoutSeconds} seconds.");
        }
        catch (HttpRequestException ex)
        {
            throw new EventTriggerException($"The request failed: {ex.Message}");
        }
    }

    private async Task ResolveAsync(JsonNode node, int projectId, CancellationToken cancellationToken)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var name in obj.Select(p => p.Key).ToList())
                {
                    if (obj[name] is JsonValue value && value.TryGetValue<string>(out var text) && SecretReferences.Find(text).Any())
                        obj[name] = await secretResolver.ResolveAsync(text, projectId, cancellationToken);
                    else
                        await ResolveAsync(obj[name], projectId, cancellationToken);
                }

                break;

            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    if (array[i] is JsonValue value && value.TryGetValue<string>(out var text) && SecretReferences.Find(text).Any())
                        array[i] = await secretResolver.ResolveAsync(text, projectId, cancellationToken);
                    else
                        await ResolveAsync(array[i], projectId, cancellationToken);
                }

                break;
        }
    }

    private static string MessageOf(JsonNode body)
    {
        var message = body is JsonObject obj
            ? Text((obj["error"] as JsonObject)?["message"]) ?? Text(obj["message"]) ?? Text(obj["error_description"]) ?? Text(obj["error"])
            : null;

        return message == null ? null : message.Length <= 300 ? message : message[..300];
    }

    private static async Task<string> ReadAsync(HttpContent content, int maxBytes, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();

        var chunk = new byte[8192];
        int read;

        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > maxBytes)
                throw new EventTriggerException($"The answer is larger than {maxBytes} bytes.");

            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static string Text(JsonNode node) => node is JsonValue value ? (value.TryGetValue<string>(out var text) ? text : value.ToJsonString()) : null;
}
