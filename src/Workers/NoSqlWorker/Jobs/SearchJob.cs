using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using NoSqlWorker.Options;
using NoSqlWorker.Services;
using System.Text;
using System.Text.Json;

namespace NoSqlWorker.Jobs;

/// <summary>
/// Runs an Elasticsearch or OpenSearch operation over its REST API: Search, Count, Index, Bulk, DeleteByQuery or Reindex.
/// </summary>
public class SearchJob(SearchClientProvider provider) : IAsyncJobWithResult<SearchJobData, SearchJobResult>
{
    private const int _maxFailureReasons = 10;

    /// <inheritdoc/>
    public async Task<SearchJobResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<SearchJobData>() ?? throw new PermanentJobException("SearchJobData is required but was null");

        var config = provider.GetConfig(data.Connection);
        var options = provider.Options;

        NoSqlRules.EnsureCredentialsAllowed(config, data.Connection, data.Credentials);

        var write = data.Operation is SearchOperation.Index or SearchOperation.Bulk or SearchOperation.DeleteByQuery or SearchOperation.Reindex;

        if (write)
            NoSqlRules.EnsureWritable(config, data.Connection, data.Operation.ToString());

        var indexText = string.IsNullOrWhiteSpace(data.Index) ? config.DefaultIndex : data.Index;
        var allowPatterns = data.Operation is SearchOperation.Search or SearchOperation.Count;
        var index = string.Join(',', SearchRequestBuilder.ValidateIndex(indexText, allowPatterns, config.AllowedIndices));
        var maxAffected = NoSqlRules.Effective(data.MaxDocs, options.MaxAffectedItems);

        var (username, password, apiKey) = SearchRequestBuilder.EffectiveCredentials(config, data.Credentials);
        var authorization = SearchRequestBuilder.BuildAuthorization(username, password, apiKey);
        var client = provider.GetClient(data.Connection);

        var result = new SearchJobResult { Operation = data.Operation.ToString(), Connection = data.Connection, Index = index };

        context.LogInformation($"{config.Flavor} {data.Operation} on '{data.Connection}' index '{index}'");

        switch (data.Operation)
        {
            case SearchOperation.Search:
                {
                    var request = SearchRequestBuilder.BuildSearch(index, data.Query, data.Size, options.MaxResultItems);
                    using var response = await SendAsync(client, request, authorization, result, context);
                    var root = response.RootElement;

                    result.Took = GetLong(root, "took");

                    if (root.TryGetProperty("hits", out var hits))
                    {
                        result.Total = hits.TryGetProperty("total", out var total)
                            ? total.ValueKind == JsonValueKind.Number ? total.GetInt64() : GetLong(total, "value")
                            : 0;

                        result.Hits = [];
                        long bytes = 0;

                        if (hits.TryGetProperty("hits", out var hitList) && hitList.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var hit in hitList.EnumerateArray())
                            {
                                bytes += hit.GetRawText().Length;

                                if (options.MaxResultBytes > 0 && bytes > options.MaxResultBytes)
                                {
                                    result.Truncated = true;
                                    break;
                                }

                                result.Hits.Add(hit.Clone());
                            }
                        }
                    }

                    if (root.TryGetProperty("aggregations", out var aggregations))
                        result.Aggregations = aggregations.Clone();

                    context.LogInformation($"{result.Hits?.Count ?? 0} hit(s) returned of {result.Total}{(result.Truncated ? " (truncated)" : "")}");
                    break;
                }

            case SearchOperation.Count:
                {
                    using var response = await SendAsync(client, SearchRequestBuilder.BuildCount(index, data.Query), authorization, result, context);

                    result.Total = GetLong(response.RootElement, "count");
                    context.LogInformation($"Count: {result.Total}");
                    break;
                }

            case SearchOperation.Index:
                {
                    using var response = await SendAsync(client, SearchRequestBuilder.BuildIndex(index, data.Document, data.DocumentId, data.Action, data.Refresh), authorization, result, context);

                    result.Id = GetString(response.RootElement, "_id");
                    result.Result = GetString(response.RootElement, "result");

                    if (result.Result == "created")
                        result.Created = 1;
                    else if (result.Result == "updated")
                        result.Updated = 1;

                    context.LogInformation($"Document {result.Id}: {result.Result}");
                    break;
                }

            case SearchOperation.Bulk:
                {
                    var request = SearchRequestBuilder.BuildBulk(index, data.Documents, data.IdField, data.Action, data.Refresh, maxAffected);
                    using var response = await SendAsync(client, request, authorization, result, context);
                    var root = response.RootElement;

                    result.Took = GetLong(root, "took");
                    result.Failures = [];

                    if (root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in items.EnumerateArray())
                        {
                            var outcome = item.EnumerateObject().FirstOrDefault().Value;

                            if (outcome.ValueKind != JsonValueKind.Object)
                                continue;

                            result.Total++;

                            if (outcome.TryGetProperty("error", out var error))
                            {
                                result.Failed++;

                                if (result.Failures.Count < _maxFailureReasons)
                                    result.Failures.Add($"{GetString(outcome, "_id")}: {Reason(error)}");
                            }
                            else if (GetString(outcome, "result") == "created")
                                result.Created++;
                            else
                                result.Updated++;
                        }
                    }

                    context.LogInformation($"Bulk: {result.Total} item(s), {result.Created} created, {result.Updated} updated, {result.Failed} failed");

                    if (result.Failed > 0 && result.Failed == result.Total)
                        throw new PermanentJobException($"Every bulk item failed, first: {result.Failures.FirstOrDefault()}");

                    break;
                }

            case SearchOperation.DeleteByQuery:
                {
                    if (!data.ConfirmDelete)
                        throw new PermanentJobException("DeleteByQuery needs ConfirmDelete = true.");

                    if (SearchRequestBuilder.IsMatchAll(data.Query) && !data.AllowMatchAll)
                        throw new PermanentJobException("DeleteByQuery with an empty or match_all query deletes every document: set AllowMatchAll = true to allow it.");

                    // Count first so a query that matches too much deletes nothing at all, rather than an arbitrary max_docs subset
                    var countResult = new SearchJobResult();

                    using (var countResponse = await SendAsync(client, SearchRequestBuilder.BuildCount(index, data.Query), authorization, countResult, context))
                    {
                        var matched = GetLong(countResponse.RootElement, "count");

                        if (matched > maxAffected)
                            throw new PermanentJobException($"Query matches {matched} document(s), over the limit of {maxAffected}; nothing was deleted. Narrow the query or raise MaxDocs (capped by the worker's MaxAffectedItems).");
                    }

                    using var response = await SendAsync(client, SearchRequestBuilder.BuildDeleteByQuery(index, data.Query, maxAffected, data.Refresh), authorization, result, context);

                    ReadByQueryCounters(response.RootElement, result);
                    context.LogInformation($"DeleteByQuery: {result.Deleted} deleted, {result.Failed} failed");
                    break;
                }

            case SearchOperation.Reindex:
                {
                    var destination = SearchRequestBuilder.ValidateIndex(data.DestinationIndex, false, config.AllowedIndices)[0];

                    if (destination == index)
                        throw new PermanentJobException("DestinationIndex must differ from Index.");

                    using var response = await SendAsync(client, SearchRequestBuilder.BuildReindex(index, destination, data.Query, maxAffected, data.Refresh), authorization, result, context);

                    ReadByQueryCounters(response.RootElement, result);
                    result.Index = $"{index} -> {destination}";
                    context.LogInformation($"Reindex: {result.Total} processed, {result.Created} created, {result.Updated} updated, {result.Failed} failed");
                    break;
                }

            default:
                throw new PermanentJobException($"Unknown search operation: {data.Operation}");
        }

        return result;
    }

    private static async Task<JsonDocument> SendAsync(HttpClient client, SearchRequest request, System.Net.Http.Headers.AuthenticationHeaderValue authorization, SearchJobResult result, IJobContext context)
    {
        using var message = new HttpRequestMessage(request.Method, new Uri(request.Path.TrimStart('/'), UriKind.Relative));

        message.Headers.Authorization = authorization;
        message.Headers.Accept.ParseAdd("application/json");

        if (request.Body != null)
            message.Content = new StringContent(request.Body, Encoding.UTF8, request.ContentType);

        using var response = await client.SendAsync(message, HttpCompletionOption.ResponseContentRead, context.CancellationToken);

        var body = await response.Content.ReadAsStringAsync(context.CancellationToken);

        result.StatusCode = (int)response.StatusCode;

        if (!response.IsSuccessStatusCode)
        {
            var reason = ErrorReason(body);
            var errorMessage = $"Search engine answered {(int)response.StatusCode}: {reason}";

            context.LogError(errorMessage);

            if (SearchRequestBuilder.IsPermanentStatus((int)response.StatusCode))
                throw new PermanentJobException(errorMessage);

            throw new HttpRequestException(errorMessage, null, response.StatusCode);
        }

        try
        {
            return JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
        }
        catch (JsonException ex)
        {
            throw new PermanentJobException("The search engine's answer is not JSON. Is the connection Url an Elasticsearch/OpenSearch endpoint?", ex);
        }
    }

    private static void ReadByQueryCounters(JsonElement root, SearchJobResult result)
    {
        result.Took = GetLong(root, "took");
        result.Total = GetLong(root, "total");
        result.Deleted = GetLong(root, "deleted");
        result.Created = GetLong(root, "created");
        result.Updated = GetLong(root, "updated");
        result.Failures = [];

        if (root.TryGetProperty("failures", out var failures) && failures.ValueKind == JsonValueKind.Array)
        {
            foreach (var failure in failures.EnumerateArray())
            {
                result.Failed++;

                if (result.Failures.Count < _maxFailureReasons)
                    result.Failures.Add(failure.TryGetProperty("cause", out var cause) ? Reason(cause) : failure.GetRawText());
            }
        }
    }

    private static string ErrorReason(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return "(no body)";

        try
        {
            using var document = JsonDocument.Parse(body);

            if (document.RootElement.TryGetProperty("error", out var error))
                return Reason(error);
        }
        catch (JsonException)
        {
        }

        return body.Length > 500 ? body[..500] : body;
    }

    private static string Reason(JsonElement error)
    {
        if (error.ValueKind == JsonValueKind.String)
            return error.GetString();

        var type = GetString(error, "type");
        var reason = GetString(error, "reason");

        if (error.TryGetProperty("root_cause", out var rootCause) && rootCause.ValueKind == JsonValueKind.Array && rootCause.GetArrayLength() > 0)
            reason ??= GetString(rootCause[0], "reason");

        return string.IsNullOrEmpty(type) ? reason ?? error.GetRawText() : $"{type}: {reason}";
    }

    private static long GetLong(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt64() : 0;

    private static string GetString(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
