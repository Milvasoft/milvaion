using Milvasoft.Milvaion.Sdk.Worker.Attributes;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace NoSqlWorker.Jobs;

/// <summary>
/// Elasticsearch/OpenSearch operations.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SearchOperation
{
    /// <summary>Run a search with Query.</summary>
    Search,

    /// <summary>Count documents matching Query.</summary>
    Count,

    /// <summary>Index one Document, optionally with DocumentId.</summary>
    Index,

    /// <summary>Index the Documents array with the bulk API.</summary>
    Bulk,

    /// <summary>Delete documents matching Query. Needs ConfirmDelete; limited by MaxDocs.</summary>
    DeleteByQuery,

    /// <summary>Copy documents matching Query from Index to DestinationIndex. Limited by MaxDocs.</summary>
    Reindex
}

/// <summary>
/// Refresh behaviour of writes.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SearchRefresh
{
    /// <summary>Do not refresh.</summary>
    None,

    /// <summary>Refresh the affected shards right away.</summary>
    True,

    /// <summary>Wait until a refresh makes the change visible.</summary>
    WaitFor
}

/// <summary>
/// Bulk action of every document.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SearchBulkAction
{
    /// <summary>Create or replace.</summary>
    Index,

    /// <summary>Create only; existing ids fail.</summary>
    Create
}

/// <summary>
/// Job data of <see cref="SearchJob"/>. One implementation for Elasticsearch and OpenSearch.
/// </summary>
public class SearchJobData
{
    /// <summary>
    /// Connection alias from the worker configuration (NoSqlWorker:Search).
    /// </summary>
    [Required]
    [Description("Elasticsearch/OpenSearch connection alias (configured in the worker's appsettings.json)")]
    [DynamicEnum(NoSqlConfigKeys.Search)]
    public string Connection { get; set; }

    /// <summary>
    /// Operation to run.
    /// </summary>
    [DefaultValue(SearchOperation.Search)]
    [Description("Search, Count, Index, Bulk, DeleteByQuery or Reindex")]
    public SearchOperation Operation { get; set; } = SearchOperation.Search;

    /// <summary>
    /// Index (or, for Search and Count, a comma-separated list or pattern such as logs-*). Empty uses the connection's
    /// DefaultIndex. Reindex: the source index.
    /// </summary>
    [Description("Index. Search/Count accept patterns like logs-*. Reindex: source index. Empty = connection default")]
    public string Index { get; set; }

    /// <summary>
    /// Search: the request body ({ "query": ..., "aggs": ..., "sort": ... }) or just a query ({ "match": {...} }).
    /// Count, DeleteByQuery and Reindex: the query. Empty matches every document.
    /// </summary>
    [Description("Search body or query, e.g. { \"query\": { \"match\": { \"status\": \"error\" } } }. Empty = match_all")]
    [CodeEditor(EditorKinds.Json)]
    [JsonConverter(typeof(RawJsonStringConverter))]
    public string Query { get; set; }

    /// <summary>
    /// Search: number of hits when the body has no size. Capped by the worker's MaxResultItems.
    /// </summary>
    [DefaultValue(10)]
    [Description("Search: hits to return when the body sets no size (capped by the worker)")]
    public int Size { get; set; } = 10;

    /// <summary>
    /// Index: the document.
    /// </summary>
    [Description("Index: the document")]
    [CodeEditor(EditorKinds.Json)]
    [JsonConverter(typeof(RawJsonStringConverter))]
    public string Document { get; set; }

    /// <summary>
    /// Index: document id. Empty lets the engine generate one.
    /// </summary>
    [Description("Index: document id (empty = generated)")]
    public string DocumentId { get; set; }

    /// <summary>
    /// Bulk: a JSON array of documents.
    /// </summary>
    [Description("Bulk: JSON array of documents")]
    [CodeEditor(EditorKinds.Json)]
    [JsonConverter(typeof(RawJsonStringConverter))]
    public string Documents { get; set; }

    /// <summary>
    /// Bulk: field of each document whose value becomes its id. The field stays in the document.
    /// </summary>
    [Description("Bulk: document field whose value becomes the _id (empty = generated)")]
    public string IdField { get; set; }

    /// <summary>
    /// Index/Bulk: create-or-replace (Index) or create-only (Create).
    /// </summary>
    [DefaultValue(SearchBulkAction.Index)]
    [Description("Index/Bulk: Index (create or replace) or Create (fail on existing ids)")]
    public SearchBulkAction Action { get; set; } = SearchBulkAction.Index;

    /// <summary>
    /// Writes: refresh behaviour.
    /// </summary>
    [DefaultValue(SearchRefresh.None)]
    [Description("Writes: None, True or WaitFor")]
    public SearchRefresh Refresh { get; set; } = SearchRefresh.None;

    /// <summary>
    /// Reindex: target index.
    /// </summary>
    [Description("Reindex: destination index")]
    public string DestinationIndex { get; set; }

    /// <summary>
    /// DeleteByQuery/Reindex: most documents to change. DeleteByQuery counts first and deletes nothing when more match.
    /// Capped by the worker's MaxAffectedItems.
    /// </summary>
    [DefaultValue(1000)]
    [Description("DeleteByQuery/Reindex: maximum documents. DeleteByQuery deletes nothing if more match")]
    public int MaxDocs { get; set; } = 1000;

    /// <summary>
    /// Must be true for DeleteByQuery.
    /// </summary>
    [DefaultValue(false)]
    [Description("Required for DeleteByQuery")]
    public bool ConfirmDelete { get; set; }

    /// <summary>
    /// DeleteByQuery: allow an empty or match_all query.
    /// </summary>
    [DefaultValue(false)]
    [Description("DeleteByQuery: allow an empty or match_all query")]
    public bool AllowMatchAll { get; set; }

    /// <summary>
    /// Optional credentials that replace the connection's.
    /// </summary>
    [Description("Optional user name/password or API key replacing the connection's. Use secret references")]
    public NoSqlCredentials Credentials { get; set; }
}
