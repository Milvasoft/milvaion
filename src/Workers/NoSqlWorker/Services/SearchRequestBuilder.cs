using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using NoSqlWorker.Jobs;
using NoSqlWorker.Options;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NoSqlWorker.Services;

/// <summary>
/// A request to an Elasticsearch or OpenSearch cluster: method, path with query string, and an optional body.
/// </summary>
/// <param name="Method">HTTP method.</param>
/// <param name="Path">Path and query string, relative to the connection URL.</param>
/// <param name="Body">Body, or null.</param>
/// <param name="ContentType">Content type of the body.</param>
public sealed record SearchRequest(HttpMethod Method, string Path, string Body, string ContentType = "application/json");

/// <summary>
/// Builds the REST requests of <see cref="SearchJob"/>. Elasticsearch 7+ and OpenSearch share these endpoints.
/// </summary>
public static class SearchRequestBuilder
{
    // Top-level keys of a search body; a query given without them is wrapped in { "query": ... }
    private static readonly HashSet<string> _bodyKeys = new(StringComparer.Ordinal)
    {
        "query", "aggs", "aggregations", "size", "from", "sort", "_source", "track_total_hits", "search_after", "post_filter",
        "highlight", "knn", "fields", "collapse", "pit", "runtime_mappings", "suggest", "min_score", "timeout", "script_fields",
        "docvalue_fields", "stored_fields", "explain", "version", "seq_no_primary_term", "indices_boost", "rescore", "terminate_after"
    };

    private static readonly char[] _invalidIndexChars = ['\\', '/', '?', '"', '<', '>', '|', ' ', '#', ':', '\t', '\r', '\n'];

    /// <summary>
    /// Validates index names. Reads may use comma-separated lists and * wildcards; writes need one concrete index. Names
    /// starting with "_" (API endpoints), "-" or "+" are refused, and system indices (".") only pass an AllowedIndices pattern
    /// that names them.
    /// </summary>
    public static IReadOnlyList<string> ValidateIndex(string index, bool allowPatterns, IReadOnlyCollection<string> allowedPatterns)
    {
        if (string.IsNullOrWhiteSpace(index))
            throw new PermanentJobException("Index is required: set it in the job data or as the connection's DefaultIndex.");

        var names = index.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        if (names.Length == 0)
            throw new PermanentJobException("Index is required.");

        if (!allowPatterns && (names.Length > 1 || names[0].Contains('*')))
            throw new PermanentJobException($"'{index}' must be a single index without wildcards for this operation.");

        foreach (var name in names)
        {
            if (name.IndexOfAny(_invalidIndexChars) >= 0 || name is "." or ".." || name[0] is '_' or '-' or '+' || name.Any(char.IsUpper) || name.Length > 255)
                throw new PermanentJobException($"'{name}' is not a valid index name.");

            if (allowedPatterns is { Count: > 0 })
            {
                if (!allowedPatterns.Any(p => PatternCovers(p, name)))
                    throw new PermanentJobException($"Index '{name}' is not allowed on this connection.");
            }
            else if (name.StartsWith('.'))
                throw new PermanentJobException($"System index '{name}' is not allowed unless the connection's AllowedIndices names it.");
        }

        return names;
    }

    /// <summary>
    /// Whether an AllowedIndices pattern covers an index name. A requested wildcard must stay inside the pattern: "logs-*"
    /// covers "logs-2026" and "logs-2026*" but not "*".
    /// </summary>
    public static bool PatternCovers(string allowedPattern, string requested)
    {
        if (string.IsNullOrWhiteSpace(allowedPattern))
            return false;

        var regex = "^" + Regex.Escape(allowedPattern.Trim()).Replace(@"\*", ".*") + "$";

        // A requested wildcard becomes a character no literal matches, so only an allowed wildcard can absorb it
        return Regex.IsMatch(requested.Replace('*', '\u0001'), regex, RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromSeconds(1));
    }

    /// <summary>
    /// Parses optional JSON. Empty gives null.
    /// </summary>
    public static JsonNode ParseJson(string json, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonNode.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new PermanentJobException($"{fieldName} is not valid JSON: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// The query part of a body or bare query. Null means match_all.
    /// </summary>
    public static JsonNode ExtractQuery(string queryJson)
    {
        var node = ParseJson(queryJson, "Query");

        if (node is null)
            return null;

        if (node is not JsonObject obj)
            throw new PermanentJobException("Query must be a JSON object.");

        if (obj.Count == 0)
            return null;

        if (obj.Any(p => _bodyKeys.Contains(p.Key)))
            return obj["query"]?.DeepClone();

        return obj.DeepClone();
    }

    /// <summary>
    /// Whether a query matches every document: empty, {} or match_all.
    /// </summary>
    public static bool IsMatchAll(string queryJson)
    {
        var query = ExtractQuery(queryJson);

        if (query is null)
            return true;

        return query is JsonObject obj && obj.Count == 1 && obj.ContainsKey("match_all");
    }

    /// <summary>
    /// Search request. A bare query is wrapped in { "query": ... }; size is set when the body has none and capped at
    /// <paramref name="maxSize"/>.
    /// </summary>
    public static SearchRequest BuildSearch(string index, string queryJson, int size, int maxSize)
    {
        var node = ParseJson(queryJson, "Query");
        JsonObject body;

        if (node is null)
            body = [];
        else if (node is not JsonObject obj)
            throw new PermanentJobException("Query must be a JSON object.");
        else if (obj.Count == 0 || obj.Any(p => _bodyKeys.Contains(p.Key)))
            body = obj;
        else
            body = new JsonObject { ["query"] = obj.DeepClone() };

        var effectiveSize = NoSqlRules.Effective(size, maxSize);

        if (body["size"] is JsonValue requested && requested.TryGetValue<int>(out var requestedSize))
            body["size"] = maxSize > 0 ? Math.Min(requestedSize, maxSize) : requestedSize;
        else
            body["size"] = effectiveSize;

        return new SearchRequest(HttpMethod.Post, $"/{index}/_search", body.ToJsonString());
    }

    /// <summary>
    /// Count request.
    /// </summary>
    public static SearchRequest BuildCount(string index, string queryJson)
    {
        var query = ExtractQuery(queryJson);
        var body = query is null ? null : new JsonObject { ["query"] = query }.ToJsonString();

        return new SearchRequest(body is null ? HttpMethod.Get : HttpMethod.Post, $"/{index}/_count", body);
    }

    /// <summary>
    /// Index request for one document.
    /// </summary>
    public static SearchRequest BuildIndex(string index, string documentJson, string documentId, SearchBulkAction action, SearchRefresh refresh)
    {
        var document = ParseJson(documentJson, "Document") as JsonObject ?? throw new PermanentJobException("Document must be a JSON object.");
        var query = RefreshQuery(refresh);

        if (string.IsNullOrWhiteSpace(documentId))
        {
            // Without an id the engine generates one; "create" needs an id
            if (action == SearchBulkAction.Create)
                throw new PermanentJobException("Action Create needs DocumentId.");

            return new SearchRequest(HttpMethod.Post, $"/{index}/_doc{query}", document.ToJsonString());
        }

        var path = action == SearchBulkAction.Create ? "_create" : "_doc";

        return new SearchRequest(HttpMethod.Put, $"/{index}/{path}/{Uri.EscapeDataString(documentId)}{query}", document.ToJsonString());
    }

    /// <summary>
    /// Bulk request: one action line and one source line per document, newline-terminated.
    /// </summary>
    public static SearchRequest BuildBulk(string index, string documentsJson, string idField, SearchBulkAction action, SearchRefresh refresh, int maxDocuments)
    {
        var node = ParseJson(documentsJson, "Documents");

        var documents = node switch
        {
            JsonArray array => array,
            JsonObject single => new JsonArray(single.DeepClone()),
            _ => throw new PermanentJobException("Documents must be a JSON array of objects.")
        };

        if (documents.Count == 0)
            throw new PermanentJobException("Documents is empty.");

        if (maxDocuments > 0 && documents.Count > maxDocuments)
            throw new PermanentJobException($"Documents has {documents.Count} items, over the limit of {maxDocuments}.");

        var actionName = action == SearchBulkAction.Create ? "create" : "index";
        var sb = new StringBuilder();
        var position = 0;

        foreach (var item in documents)
        {
            position++;

            if (item is not JsonObject document)
                throw new PermanentJobException($"Document {position} is not a JSON object.");

            var meta = new JsonObject { ["_index"] = index };

            if (!string.IsNullOrWhiteSpace(idField))
            {
                var id = document[idField];

                if (id is null || id is JsonObject or JsonArray)
                    throw new PermanentJobException($"Document {position} has no scalar '{idField}' field for its id.");

                meta["_id"] = id is JsonValue v && v.TryGetValue<string>(out var s) ? s : id.ToJsonString();
            }
            else if (action == SearchBulkAction.Create)
                throw new PermanentJobException("Action Create needs IdField.");

            sb.Append(new JsonObject { [actionName] = meta }.ToJsonString()).Append('\n');
            sb.Append(document.ToJsonString()).Append('\n');
        }

        return new SearchRequest(HttpMethod.Post, $"/_bulk{RefreshQuery(refresh)}", sb.ToString(), "application/x-ndjson");
    }

    /// <summary>
    /// Delete-by-query request, capped by max_docs. Version conflicts are skipped rather than aborting halfway.
    /// </summary>
    public static SearchRequest BuildDeleteByQuery(string index, string queryJson, int maxDocs, SearchRefresh refresh)
    {
        var query = ExtractQuery(queryJson) ?? new JsonObject { ["match_all"] = new JsonObject() };
        var refreshPart = refresh == SearchRefresh.None ? "" : "&refresh=true";

        return new SearchRequest(HttpMethod.Post,
                                 $"/{index}/_delete_by_query?conflicts=proceed&wait_for_completion=true&max_docs={maxDocs}{refreshPart}",
                                 new JsonObject { ["query"] = query }.ToJsonString());
    }

    /// <summary>
    /// Reindex request, capped by max_docs.
    /// </summary>
    public static SearchRequest BuildReindex(string sourceIndex, string destinationIndex, string queryJson, int maxDocs, SearchRefresh refresh)
    {
        var source = new JsonObject { ["index"] = sourceIndex };
        var query = ExtractQuery(queryJson);

        if (query is not null)
            source["query"] = query;

        var body = new JsonObject
        {
            ["source"] = source,
            ["dest"] = new JsonObject { ["index"] = destinationIndex },
            ["max_docs"] = maxDocs
        };

        var refreshPart = refresh == SearchRefresh.None ? "" : "&refresh=true";

        return new SearchRequest(HttpMethod.Post, $"/_reindex?wait_for_completion=true{refreshPart}", body.ToJsonString());
    }

    /// <summary>
    /// Authorization header: the API key when there is one, otherwise basic authentication, otherwise none.
    /// </summary>
    public static AuthenticationHeaderValue BuildAuthorization(string username, string password, string apiKey)
    {
        if (!string.IsNullOrWhiteSpace(apiKey))
            return new AuthenticationHeaderValue("ApiKey", apiKey.Trim());

        if (!string.IsNullOrEmpty(username))
            return new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}")));

        return null;
    }

    /// <summary>
    /// The credentials in force: the job's when it sets any, otherwise the connection's.
    /// </summary>
    public static (string Username, string Password, string ApiKey) EffectiveCredentials(SearchConnectionConfig config, NoSqlCredentials credentials)
        => credentials?.HasAny() == true
            ? (credentials.Username, credentials.Password, credentials.ApiKey)
            : (config.Username, config.Password, config.ApiKey);

    /// <summary>
    /// Whether an engine status will fail again on retry.
    /// </summary>
    public static bool IsPermanentStatus(int statusCode) => statusCode is 400 or 401 or 403 or 404 or 405 or 409 or 413;

    private static string RefreshQuery(SearchRefresh refresh) => refresh switch
    {
        SearchRefresh.True => "?refresh=true",
        SearchRefresh.WaitFor => "?refresh=wait_for",
        _ => ""
    };
}
