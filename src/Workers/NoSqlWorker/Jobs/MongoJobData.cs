using Milvasoft.Milvaion.Sdk.Worker.Attributes;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace NoSqlWorker.Jobs;

/// <summary>
/// MongoDB operations.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MongoOperation
{
    /// <summary>Find documents with Filter, Projection, Sort, Skip and Limit.</summary>
    Find,

    /// <summary>Count documents matching Filter.</summary>
    Count,

    /// <summary>Run an aggregation Pipeline.</summary>
    Aggregate,

    /// <summary>Insert Documents.</summary>
    InsertMany,

    /// <summary>Update the first document matching Filter with Update.</summary>
    UpdateOne,

    /// <summary>Update every document matching Filter with Update. Needs ConfirmDestructive.</summary>
    UpdateMany,

    /// <summary>Delete the first document matching Filter. Needs ConfirmDestructive.</summary>
    DeleteOne,

    /// <summary>Delete every document matching Filter. Needs ConfirmDestructive.</summary>
    DeleteMany,

    /// <summary>Run the write Operations in one bulk write.</summary>
    Bulk
}

/// <summary>
/// Job data of <see cref="MongoJob"/>. JSON fields accept MongoDB Extended JSON ({"$oid": "..."}, {"$date": "..."}) and
/// can be written as JSON or as a string holding JSON.
/// </summary>
public class MongoJobData
{
    /// <summary>
    /// Connection alias from the worker configuration (NoSqlWorker:MongoDb).
    /// </summary>
    [Required]
    [Description("MongoDB connection alias (configured in the worker's appsettings.json)")]
    [DynamicEnum(NoSqlConfigKeys.MongoDb)]
    public string Connection { get; set; }

    /// <summary>
    /// Database. Empty uses the connection's DefaultDatabase or the database of its connection string.
    /// </summary>
    [Description("Database. Empty uses the connection's default")]
    public string Database { get; set; }

    /// <summary>
    /// Collection.
    /// </summary>
    [Required]
    [Description("Collection")]
    public string Collection { get; set; }

    /// <summary>
    /// Operation to run.
    /// </summary>
    [DefaultValue(MongoOperation.Find)]
    [Description("Find, Count, Aggregate, InsertMany, UpdateOne, UpdateMany, DeleteOne, DeleteMany or Bulk")]
    public MongoOperation Operation { get; set; } = MongoOperation.Find;

    /// <summary>
    /// Query filter, for example { "status": "A", "qty": { "$lt": 30 } }. Empty matches every document.
    /// </summary>
    [Description("Query filter, e.g. { \"status\": \"A\" }. Empty matches every document")]
    [CodeEditor(EditorKinds.Json)]
    [JsonConverter(typeof(RawJsonStringConverter))]
    public string Filter { get; set; }

    /// <summary>
    /// Find: projection, for example { "name": 1, "_id": 0 }.
    /// </summary>
    [Description("Find: projection, e.g. { \"name\": 1, \"_id\": 0 }")]
    [CodeEditor(EditorKinds.Json)]
    [JsonConverter(typeof(RawJsonStringConverter))]
    public string Projection { get; set; }

    /// <summary>
    /// Find: sort, for example { "createdAt": -1 }.
    /// </summary>
    [Description("Find: sort, e.g. { \"createdAt\": -1 }")]
    [CodeEditor(EditorKinds.Json)]
    [JsonConverter(typeof(RawJsonStringConverter))]
    public string Sort { get; set; }

    /// <summary>
    /// Find/Aggregate: most documents to return. Capped by the worker's MaxResultItems.
    /// </summary>
    [DefaultValue(100)]
    [Description("Find/Aggregate: maximum documents to return (capped by the worker)")]
    public int Limit { get; set; } = 100;

    /// <summary>
    /// Find: documents to skip.
    /// </summary>
    [DefaultValue(0)]
    [Description("Find: documents to skip")]
    public int Skip { get; set; }

    /// <summary>
    /// Aggregate: pipeline stages as a JSON array.
    /// </summary>
    [Description("Aggregate: pipeline as a JSON array, e.g. [ { \"$match\": {...} }, { \"$group\": {...} } ]")]
    [CodeEditor(EditorKinds.Json)]
    [JsonConverter(typeof(RawJsonStringConverter))]
    public string Pipeline { get; set; }

    /// <summary>
    /// InsertMany: a JSON array of documents, or one document.
    /// </summary>
    [Description("InsertMany: JSON array of documents (or one document)")]
    [CodeEditor(EditorKinds.Json)]
    [JsonConverter(typeof(RawJsonStringConverter))]
    public string Documents { get; set; }

    /// <summary>
    /// UpdateOne/UpdateMany: update document ({ "$set": {...} }) or update pipeline (JSON array).
    /// </summary>
    [Description("UpdateOne/UpdateMany: update, e.g. { \"$set\": { \"status\": \"B\" } }, or an update pipeline array")]
    [CodeEditor(EditorKinds.Json)]
    [JsonConverter(typeof(RawJsonStringConverter))]
    public string Update { get; set; }

    /// <summary>
    /// UpdateOne/UpdateMany: insert a document when none matches.
    /// </summary>
    [DefaultValue(false)]
    [Description("UpdateOne/UpdateMany: insert when nothing matches")]
    public bool Upsert { get; set; }

    /// <summary>
    /// Bulk: write models as a JSON array, each one of insertOne, updateOne, updateMany, replaceOne, deleteOne, deleteMany,
    /// for example [ { "insertOne": { "document": {...} } }, { "deleteOne": { "filter": {...} } } ].
    /// </summary>
    [Description("Bulk: JSON array of { insertOne | updateOne | updateMany | replaceOne | deleteOne | deleteMany: {...} }")]
    [CodeEditor(EditorKinds.Json)]
    [JsonConverter(typeof(RawJsonStringConverter))]
    public string Operations { get; set; }

    /// <summary>
    /// InsertMany/Bulk: stop at the first error.
    /// </summary>
    [DefaultValue(true)]
    [Description("InsertMany/Bulk: stop at the first error")]
    public bool Ordered { get; set; } = true;

    /// <summary>
    /// Must be true for UpdateMany, DeleteOne, DeleteMany and bulk writes that delete or update many.
    /// </summary>
    [DefaultValue(false)]
    [Description("Required for UpdateMany, DeleteOne, DeleteMany and Bulk with deletes or updateMany")]
    public bool ConfirmDestructive { get; set; }

    /// <summary>
    /// Allows an empty filter on updates and deletes, which targets every document of the collection.
    /// </summary>
    [DefaultValue(false)]
    [Description("Allow an empty filter on updates and deletes (targets the whole collection)")]
    public bool AllowEmptyFilter { get; set; }

    /// <summary>
    /// UpdateMany/DeleteMany: most documents the job may change; the job counts first and fails without changing anything when
    /// more match. Bulk: most write models. Capped by the worker's MaxAffectedItems.
    /// </summary>
    [DefaultValue(1000)]
    [Description("UpdateMany/DeleteMany: maximum documents to change (counted first). Bulk: maximum operations")]
    public int MaxAffected { get; set; } = 1000;

    /// <summary>
    /// Optional credentials that replace the connection's.
    /// </summary>
    [Description("Optional user name/password replacing the connection's. Use secret references")]
    public NoSqlCredentials Credentials { get; set; }
}
