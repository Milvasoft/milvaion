using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using NoSqlWorker.Services;
using System.Text.Json;

namespace NoSqlWorker.Jobs;

/// <summary>
/// Runs a MongoDB operation: Find, Count, Aggregate, InsertMany, UpdateOne, UpdateMany, DeleteOne, DeleteMany or Bulk.
/// </summary>
public class MongoJob(MongoClientProvider provider) : IAsyncJobWithResult<MongoJobData, MongoJobResult>
{
    private static readonly JsonWriterSettings _jsonSettings = new() { OutputMode = JsonOutputMode.RelaxedExtendedJson };

    /// <inheritdoc/>
    public async Task<MongoJobResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<MongoJobData>() ?? throw new PermanentJobException("MongoJobData is required but was null");

        var config = provider.GetConfig(data.Connection);
        var options = provider.Options;
        var maxAffected = NoSqlRules.Effective(data.MaxAffected, options.MaxAffectedItems);

        MongoRules.EnsureAllowed(data, config, data.Connection, maxAffected);

        var database = MongoClientProvider.ResolveDatabase(config, data.Connection, data.Database);
        var client = provider.GetClient(data.Connection, data.Credentials);
        var collection = client.GetDatabase(database).GetCollection<BsonDocument>(data.Collection.Trim());
        var ct = context.CancellationToken;

        context.LogInformation($"MongoDB {data.Operation} on '{data.Connection}' {database}.{data.Collection}");

        var result = new MongoJobResult
        {
            Operation = data.Operation.ToString(),
            Connection = data.Connection,
            Database = database,
            Collection = data.Collection
        };

        try
        {
            switch (data.Operation)
            {
                case MongoOperation.Find:
                    {
                        var limit = NoSqlRules.Effective(data.Limit, options.MaxResultItems);
                        var find = collection.Find(ParseDocument(data.Filter, "Filter"));

                        if (!string.IsNullOrWhiteSpace(data.Projection))
                            find = find.Project<BsonDocument>(ParseDocument(data.Projection, "Projection"));

                        if (!string.IsNullOrWhiteSpace(data.Sort))
                            find = find.Sort(ParseDocument(data.Sort, "Sort"));

                        if (data.Skip > 0)
                            find = find.Skip(data.Skip);

                        var documents = await find.Limit(limit + 1).ToListAsync(ct);

                        FillDocuments(result, documents, limit, options.MaxResultBytes);
                        break;
                    }

                case MongoOperation.Count:
                    result.Count = await collection.CountDocumentsAsync(ParseDocument(data.Filter, "Filter"), cancellationToken: ct);
                    break;

                case MongoOperation.Aggregate:
                    {
                        var limit = NoSqlRules.Effective(data.Limit, options.MaxResultItems);
                        var stages = ParseArray(data.Pipeline, "Pipeline").Select(ToStage).ToList();

                        // A read pipeline gets a $limit so the server never sends more than can be returned
                        if (!MongoRules.PipelineWrites(data.Pipeline))
                            stages.Add(new BsonDocument("$limit", limit + 1));

                        using var cursor = await collection.AggregateAsync(PipelineDefinition<BsonDocument, BsonDocument>.Create(stages), cancellationToken: ct);
                        var documents = await cursor.ToListAsync(ct);

                        FillDocuments(result, documents, limit, options.MaxResultBytes);
                        break;
                    }

                case MongoOperation.InsertMany:
                    {
                        var documents = ParseDocuments(data.Documents);

                        if (documents.Count > maxAffected)
                            throw new PermanentJobException($"Documents has {documents.Count} items, over the limit of {maxAffected}.");

                        await collection.InsertManyAsync(documents, new InsertManyOptions { IsOrdered = data.Ordered }, ct);

                        result.InsertedCount = documents.Count;
                        result.InsertedIds = [.. documents.Select(d => ToJsonElement(d.GetValue("_id", BsonNull.Value)))];
                        break;
                    }

                case MongoOperation.UpdateOne:
                case MongoOperation.UpdateMany:
                    {
                        var filter = ParseDocument(data.Filter, "Filter");
                        var update = ParseUpdate(data.Update);
                        var updateOptions = new UpdateOptions { IsUpsert = data.Upsert };

                        if (data.Operation == MongoOperation.UpdateMany)
                            await EnsureCountWithinAsync(collection, filter, maxAffected, "UpdateMany", ct);

                        var update_ = data.Operation == MongoOperation.UpdateOne
                            ? await collection.UpdateOneAsync(filter, update, updateOptions, ct)
                            : await collection.UpdateManyAsync(filter, update, updateOptions, ct);

                        result.MatchedCount = update_.IsAcknowledged ? update_.MatchedCount : 0;
                        result.ModifiedCount = update_.IsAcknowledged && update_.IsModifiedCountAvailable ? update_.ModifiedCount : 0;

                        if (update_.IsAcknowledged && update_.UpsertedId != null)
                        {
                            result.UpsertedCount = 1;
                            result.UpsertedId = ToJsonElement(update_.UpsertedId);
                        }

                        break;
                    }

                case MongoOperation.DeleteOne:
                    result.DeletedCount = (await collection.DeleteOneAsync(ParseDocument(data.Filter, "Filter"), ct)).DeletedCount;
                    break;

                case MongoOperation.DeleteMany:
                    {
                        var filter = ParseDocument(data.Filter, "Filter");

                        await EnsureCountWithinAsync(collection, filter, maxAffected, "DeleteMany", ct);

                        result.DeletedCount = (await collection.DeleteManyAsync(filter, ct)).DeletedCount;
                        break;
                    }

                case MongoOperation.Bulk:
                    {
                        var models = MongoRules.ParseBulkOperations(data.Operations).Select(o => ToWriteModel(o.Kind, o.Body)).ToList();
                        var bulk = await collection.BulkWriteAsync(models, new BulkWriteOptions { IsOrdered = data.Ordered }, ct);

                        result.InsertedCount = bulk.InsertedCount;
                        result.MatchedCount = bulk.MatchedCount;
                        result.ModifiedCount = bulk.IsModifiedCountAvailable ? bulk.ModifiedCount : 0;
                        result.DeletedCount = bulk.DeletedCount;
                        result.UpsertedCount = bulk.Upserts?.Count ?? 0;
                        break;
                    }

                default:
                    throw new PermanentJobException($"Unknown MongoDB operation: {data.Operation}");
            }
        }
        catch (Exception ex) when (IsPermanent(ex))
        {
            context.LogError($"MongoDB {data.Operation} failed: {ex.Message}");
            throw new PermanentJobException($"MongoDB error: {ex.Message}", ex);
        }

        context.LogInformation(Summarize(result));

        return result;
    }

    private static async Task EnsureCountWithinAsync(IMongoCollection<BsonDocument> collection, BsonDocument filter, int maxAffected, string operation, CancellationToken ct)
    {
        var count = await collection.CountDocumentsAsync(filter, new CountOptions { Limit = maxAffected + 1L }, ct);

        if (count > maxAffected)
            throw new PermanentJobException($"{operation} matches more than {maxAffected} document(s); nothing was changed. Narrow the filter or raise MaxAffected (capped by the worker's MaxAffectedItems).");
    }

    private static void FillDocuments(MongoJobResult result, List<BsonDocument> documents, int limit, long maxBytes)
    {
        result.Documents = [];
        result.Truncated = documents.Count > limit;

        long bytes = 0;

        foreach (var document in documents.Take(limit))
        {
            var json = document.ToJson(_jsonSettings);

            bytes += json.Length;

            if (maxBytes > 0 && bytes > maxBytes)
            {
                result.Truncated = true;
                break;
            }

            using var parsed = JsonDocument.Parse(json);
            result.Documents.Add(parsed.RootElement.Clone());
        }

        result.Count = result.Documents.Count;
    }

    private static string Summarize(MongoJobResult r) => r.Operation switch
    {
        "Find" or "Aggregate" => $"Returned {r.Count} document(s){(r.Truncated ? " (truncated)" : "")}",
        "Count" => $"Count: {r.Count}",
        _ => $"Inserted {r.InsertedCount}, matched {r.MatchedCount}, modified {r.ModifiedCount}, deleted {r.DeletedCount}, upserted {r.UpsertedCount}"
    };

    internal static BsonDocument ParseDocument(string json, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            return BsonDocument.Parse(json);
        }
        catch (Exception ex) when (ex is FormatException or BsonException)
        {
            throw new PermanentJobException($"{fieldName} is not a valid JSON document: {ex.Message}", ex);
        }
    }

    private static BsonArray ParseArray(string json, string fieldName)
    {
        try
        {
            return BsonSerializer.Deserialize<BsonArray>(json);
        }
        catch (Exception ex) when (ex is FormatException or BsonException)
        {
            throw new PermanentJobException($"{fieldName} must be a JSON array: {ex.Message}", ex);
        }
    }

    private static BsonDocument ToStage(BsonValue value)
        => value is BsonDocument stage ? stage : throw new PermanentJobException("Every pipeline stage must be a JSON object.");

    private static List<BsonDocument> ParseDocuments(string json)
    {
        if (json.TrimStart().StartsWith('['))
            return [.. ParseArray(json, "Documents").Select(v => v as BsonDocument ?? throw new PermanentJobException("Every item of Documents must be a JSON object."))];

        return [ParseDocument(json, "Documents")];
    }

    private static UpdateDefinition<BsonDocument> ParseUpdate(string json)
    {
        if (json.TrimStart().StartsWith('['))
            return new PipelineUpdateDefinition<BsonDocument>(PipelineDefinition<BsonDocument, BsonDocument>.Create(ParseArray(json, "Update").Select(ToStage)));

        return new BsonDocumentUpdateDefinition<BsonDocument>(ParseDocument(json, "Update"));
    }

    private static WriteModel<BsonDocument> ToWriteModel(string kind, string body)
    {
        var spec = ParseDocument(body, kind);
        var filter = spec.TryGetValue("filter", out var f) && f is BsonDocument fd ? fd : [];
        var upsert = spec.TryGetValue("upsert", out var u) && u.IsBoolean && u.AsBoolean;

        UpdateDefinition<BsonDocument> Update() => spec.TryGetValue("update", out var update)
            ? update switch
            {
                BsonDocument doc => new BsonDocumentUpdateDefinition<BsonDocument>(doc),
                BsonArray stages => new PipelineUpdateDefinition<BsonDocument>(PipelineDefinition<BsonDocument, BsonDocument>.Create(stages.Select(ToStage))),
                _ => throw new PermanentJobException($"{kind}: update must be a document or a pipeline.")
            }
            : throw new PermanentJobException($"{kind} needs update.");

        BsonDocument Doc(string name) => spec.TryGetValue(name, out var value) && value is BsonDocument doc
            ? doc
            : throw new PermanentJobException($"{kind} needs {name}.");

        return kind switch
        {
            "insertOne" => new InsertOneModel<BsonDocument>(Doc("document")),
            "updateOne" => new UpdateOneModel<BsonDocument>(filter, Update()) { IsUpsert = upsert },
            "updateMany" => new UpdateManyModel<BsonDocument>(filter, Update()) { IsUpsert = upsert },
            "replaceOne" => new ReplaceOneModel<BsonDocument>(filter, Doc("replacement")) { IsUpsert = upsert },
            "deleteOne" => new DeleteOneModel<BsonDocument>(filter),
            "deleteMany" => new DeleteManyModel<BsonDocument>(filter),
            _ => throw new PermanentJobException($"Unknown bulk operation '{kind}'.")
        };
    }

    private static JsonElement ToJsonElement(BsonValue value)
    {
        using var parsed = JsonDocument.Parse(new BsonDocument("v", value ?? BsonNull.Value).ToJson(_jsonSettings));

        return parsed.RootElement.GetProperty("v").Clone();
    }

    private static bool IsPermanent(Exception ex) => ex switch
    {
        PermanentJobException => false,
        MongoAuthenticationException => true,
        MongoWriteException or MongoBulkWriteException => true,
        MongoCommandException command => command.Code is 2 or 9 or 13 or 14 or 18 or 26 or 40 or 52 or 168 or 11000 or 13297 or 17124 or 40324 or 40415,
        FormatException or BsonException => true,
        _ => false
    };
}
