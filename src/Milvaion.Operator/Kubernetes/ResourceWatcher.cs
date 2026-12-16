using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using k8s;
using k8s.Autorest;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Operator.Resources;

namespace Milvaion.Operator.Kubernetes;

/// <summary>
/// Lists and watches the operator's custom resources and queues every one it sees.
/// </summary>
/// <remarks>
/// Each kind, in each watched namespace (or the whole cluster), is listed, then watched from the list's resource
/// version. A watch ends after the resync interval, and the kind is listed again: every resource is queued at least
/// that often, which is when retries and re-applies happen.
/// </remarks>
public sealed class ResourceWatcher(IKubernetes client, WorkQueue queue, IOptions<OperatorOptions> options, ILogger<ResourceWatcher> logger) : BackgroundService
{
    private readonly OperatorOptions _options = options.Value;

    /// <inheritdoc/>
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var namespaces = _options.WatchNamespaces?.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().ToList() ?? [];
        var scopes = namespaces.Count > 0 ? namespaces.Cast<string>() : [null];

        var loops = from kind in ResourceKinds.All
                    from ns in scopes
                    select WatchLoopAsync(kind, ns, stoppingToken);

        return Task.WhenAll(loops);
    }

    private async Task WatchLoopAsync(ResourceKind kind, string ns, CancellationToken stoppingToken)
    {
        var scope = ns ?? "all namespaces";
        var delay = TimeSpan.FromSeconds(1);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var resourceVersion = await ListAsync(kind, ns, stoppingToken);

                await WatchAsync(kind, ns, resourceVersion, stoppingToken);

                delay = TimeSpan.FromSeconds(1);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (HttpOperationException ex) when (ex.Response?.StatusCode == HttpStatusCode.NotFound)
            {
                logger.LogError("The {Plural}.{Group} CRD is not installed; install the CRDs (helm: operator.installCRDs). Retrying in a minute.", kind.Plural, ResourceKinds.Group);
                delay = TimeSpan.FromMinutes(1);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Watching {Kind} in {Scope} failed; listing again in {Delay}.", kind.Kind, scope, delay);
                delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 60));
            }

            await Task.Delay(delay, stoppingToken).ContinueWith(_ => { }, CancellationToken.None);
        }
    }

    private async Task<string> ListAsync(ResourceKind kind, string ns, CancellationToken cancellationToken)
    {
        var list = ns is null
            ? await client.CustomObjects.ListClusterCustomObjectAsync(ResourceKinds.Group, ResourceKinds.Version, kind.Plural, cancellationToken: cancellationToken)
            : await client.CustomObjects.ListNamespacedCustomObjectAsync(ResourceKinds.Group, ResourceKinds.Version, ns, kind.Plural, cancellationToken: cancellationToken);

        var element = (JsonElement)list;

        if (element.TryGetProperty("items", out var items))
        {
            foreach (var item in items.EnumerateArray())
                Enqueue(kind, item);
        }

        return element.GetProperty("metadata").TryGetProperty("resourceVersion", out var rv) ? rv.GetString() : null;
    }

    private async Task WatchAsync(ResourceKind kind, string ns, string resourceVersion, CancellationToken cancellationToken)
    {
        var timeout = Math.Max(_options.ResyncSeconds, 10);

        var events = ns is null
            ? client.CustomObjects.WatchListClusterCustomObjectAsync(ResourceKinds.Group, ResourceKinds.Version, kind.Plural,
                                                                     allowWatchBookmarks: true, resourceVersion: resourceVersion,
                                                                     timeoutSeconds: timeout, cancellationToken: cancellationToken)
            : client.CustomObjects.WatchListNamespacedCustomObjectAsync(ResourceKinds.Group, ResourceKinds.Version, ns, kind.Plural,
                                                                        allowWatchBookmarks: true, resourceVersion: resourceVersion,
                                                                        timeoutSeconds: timeout, cancellationToken: cancellationToken);

        await foreach (var (type, item) in events)
        {
            switch (type)
            {
                case WatchEventType.Added:
                case WatchEventType.Modified:
                    if (item is JsonElement element)
                        Enqueue(kind, element);

                    break;

                // Gone (410) and other errors: list again.
                case WatchEventType.Error:
                    return;

                // The finalizer is gone by then, nothing to do.
                case WatchEventType.Deleted:
                case WatchEventType.Bookmark:
                default:
                    break;
            }
        }
    }

    private void Enqueue(ResourceKind kind, JsonElement item)
    {
        if (JsonNode.Parse(item.GetRawText()) is not JsonObject node)
            return;

        // List items always carry their kind, but nothing is lost by making sure.
        node["kind"] ??= kind.Kind;

        var resource = MilvaionResource.FromJson(node);

        if (resource is not null)
            queue.Enqueue(resource);
    }
}
