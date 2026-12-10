using System.ComponentModel;
using System.Text.Json;

namespace NoSqlWorker.Jobs;

/// <summary>
/// Result of <see cref="MongoJob"/>. Documents are relaxed Extended JSON.
/// </summary>
public class MongoJobResult
{
    /// <summary>Operation run.</summary>
    [Description("Operation run")]
    public string Operation { get; set; }

    /// <summary>Connection alias used.</summary>
    [Description("Connection alias used")]
    public string Connection { get; set; }

    /// <summary>Database.</summary>
    [Description("Database")]
    public string Database { get; set; }

    /// <summary>Collection.</summary>
    [Description("Collection")]
    public string Collection { get; set; }

    /// <summary>Find/Aggregate: documents returned. Count: the count.</summary>
    [Description("Find/Aggregate: documents returned. Count: the count")]
    public long Count { get; set; }

    /// <summary>Find/Aggregate: the documents.</summary>
    [Description("Find/Aggregate: the documents. Map e.g. documents[0].name")]
    public List<JsonElement> Documents { get; set; }

    /// <summary>True when more documents matched than were returned.</summary>
    [Description("True when more documents matched than were returned")]
    public bool Truncated { get; set; }

    /// <summary>Insert/Bulk: documents inserted.</summary>
    [Description("Documents inserted")]
    public long InsertedCount { get; set; }

    /// <summary>InsertMany: ids of the inserted documents.</summary>
    [Description("InsertMany: ids of the inserted documents")]
    public List<JsonElement> InsertedIds { get; set; }

    /// <summary>Updates: documents matched.</summary>
    [Description("Documents matched by updates")]
    public long MatchedCount { get; set; }

    /// <summary>Updates: documents modified.</summary>
    [Description("Documents modified")]
    public long ModifiedCount { get; set; }

    /// <summary>Deletes: documents deleted.</summary>
    [Description("Documents deleted")]
    public long DeletedCount { get; set; }

    /// <summary>Upserts: documents inserted by upsert.</summary>
    [Description("Documents inserted by upsert")]
    public long UpsertedCount { get; set; }

    /// <summary>UpdateOne/UpdateMany: id of the upserted document.</summary>
    [Description("Id of the upserted document")]
    public JsonElement? UpsertedId { get; set; }
}

/// <summary>
/// Result of <see cref="RedisJob"/>.
/// </summary>
public class RedisJobResult
{
    /// <summary>Operation run.</summary>
    [Description("Operation run")]
    public string Operation { get; set; }

    /// <summary>Connection alias used.</summary>
    [Description("Connection alias used")]
    public string Connection { get; set; }

    /// <summary>Database number used.</summary>
    [Description("Database number used")]
    public int Database { get; set; }

    /// <summary>Get (single key), ListPop (single item): the value; null when missing.</summary>
    [Description("Get/ListPop: the value (null when missing)")]
    public string Value { get; set; }

    /// <summary>Get with Keys: value by key (null when missing).</summary>
    [Description("Get with keys: value by key")]
    public Dictionary<string, string> Values { get; set; }

    /// <summary>Keys, DeleteByPattern: keys found or deleted. ListPop/ListRange: items.</summary>
    [Description("Keys/DeleteByPattern: keys. ListPop/ListRange: items")]
    public List<string> Items { get; set; }

    /// <summary>Number of keys, items or receivers the operation counted.</summary>
    [Description("Keys deleted or found, list length after push, items read, or Publish receivers")]
    public long Count { get; set; }

    /// <summary>Set: whether the value was written (false when the condition was not met).</summary>
    [Description("Set: whether the value was written")]
    public bool Written { get; set; }

    /// <summary>True when more keys matched than were returned.</summary>
    [Description("True when more keys matched than were returned")]
    public bool Truncated { get; set; }
}

/// <summary>
/// Result of <see cref="SearchJob"/>.
/// </summary>
public class SearchJobResult
{
    /// <summary>Operation run.</summary>
    [Description("Operation run")]
    public string Operation { get; set; }

    /// <summary>Connection alias used.</summary>
    [Description("Connection alias used")]
    public string Connection { get; set; }

    /// <summary>Index used.</summary>
    [Description("Index used")]
    public string Index { get; set; }

    /// <summary>HTTP status of the engine's answer.</summary>
    [Description("HTTP status of the answer")]
    public int StatusCode { get; set; }

    /// <summary>Milliseconds the engine took.</summary>
    [Description("Milliseconds the engine took")]
    public long Took { get; set; }

    /// <summary>Search: total hits. Count: the count. DeleteByQuery/Reindex: documents processed.</summary>
    [Description("Search: total hits. Count: the count. DeleteByQuery/Reindex: documents processed")]
    public long Total { get; set; }

    /// <summary>Search: hits (each with _id, _index, _source...).</summary>
    [Description("Search: hits with _id, _index and _source. Map e.g. hits[0]._source.name")]
    public List<JsonElement> Hits { get; set; }

    /// <summary>Search: aggregations.</summary>
    [Description("Search: aggregations")]
    public JsonElement? Aggregations { get; set; }

    /// <summary>True when hits were left out to stay under the worker's result size limit.</summary>
    [Description("True when hits were left out because of the result size limit")]
    public bool Truncated { get; set; }

    /// <summary>Index: id of the document. </summary>
    [Description("Index: document id")]
    public string Id { get; set; }

    /// <summary>Index: created, updated...</summary>
    [Description("Index: created or updated")]
    public string Result { get; set; }

    /// <summary>Bulk/Reindex: documents created.</summary>
    [Description("Documents created")]
    public long Created { get; set; }

    /// <summary>Bulk/Reindex: documents updated.</summary>
    [Description("Documents updated")]
    public long Updated { get; set; }

    /// <summary>DeleteByQuery: documents deleted.</summary>
    [Description("Documents deleted")]
    public long Deleted { get; set; }

    /// <summary>Bulk/DeleteByQuery/Reindex: documents that failed.</summary>
    [Description("Documents that failed")]
    public long Failed { get; set; }

    /// <summary>First failure reasons.</summary>
    [Description("First failure reasons")]
    public List<string> Failures { get; set; }
}
