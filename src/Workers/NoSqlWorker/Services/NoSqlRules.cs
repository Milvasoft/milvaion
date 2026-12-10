using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using NoSqlWorker.Jobs;
using NoSqlWorker.Options;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NoSqlWorker.Services;

/// <summary>
/// Limits and connection checks every NoSQL job shares.
/// </summary>
public static class NoSqlRules
{
    /// <summary>
    /// The smaller of what the job asks for and the worker's ceiling. Zero or negative requests get the ceiling.
    /// </summary>
    public static int Effective(int requested, int hardLimit)
    {
        if (hardLimit <= 0)
            return requested > 0 ? requested : int.MaxValue;

        return requested <= 0 ? hardLimit : Math.Min(requested, hardLimit);
    }

    /// <summary>
    /// The configured connection of an alias, or a <see cref="PermanentJobException"/> listing the available ones.
    /// </summary>
    public static T ResolveConnection<T>(IReadOnlyDictionary<string, T> connections, string name, string kind) where T : NoSqlConnectionConfig
    {
        if (string.IsNullOrWhiteSpace(name) || connections == null || !connections.TryGetValue(name.Trim(), out var config) || config == null)
            throw new PermanentJobException($"{kind} connection '{name}' not found. Available: {string.Join(", ", connections?.Keys ?? [])}");

        return config;
    }

    /// <summary>
    /// Refuses job credentials on a connection that does not accept them.
    /// </summary>
    public static void EnsureCredentialsAllowed(NoSqlConnectionConfig config, string name, NoSqlCredentials credentials)
    {
        if (credentials?.HasAny() == true && !config.AllowJobCredentials)
            throw new PermanentJobException($"Connection '{name}' does not accept credentials from job data (AllowJobCredentials is false).");
    }

    /// <summary>
    /// Refuses writes on a read-only connection.
    /// </summary>
    public static void EnsureWritable(NoSqlConnectionConfig config, string name, string operation)
    {
        if (config.ReadOnly)
            throw new PermanentJobException($"Connection '{name}' is read-only; {operation} is not allowed.");
    }

    /// <summary>
    /// A cache key for a client of a connection with given credentials. Credentials are hashed, never kept as text.
    /// </summary>
    public static string ClientCacheKey(string connectionName, NoSqlCredentials credentials)
    {
        if (credentials?.HasAny() != true)
            return connectionName;

        var material = $"{credentials.Username}\n{credentials.Password}\n{credentials.ApiKey}";

        return connectionName + "#" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
    }
}

/// <summary>
/// Checks of MongoDB jobs that need no server.
/// </summary>
public static class MongoRules
{
    /// <summary>
    /// Write model names a Bulk job may use.
    /// </summary>
    public static readonly IReadOnlySet<string> BulkKinds = new HashSet<string>(StringComparer.Ordinal)
    {
        "insertOne", "updateOne", "updateMany", "replaceOne", "deleteOne", "deleteMany"
    };

    /// <summary>
    /// Whether an operation changes data.
    /// </summary>
    public static bool IsWrite(MongoOperation operation)
        => operation is MongoOperation.InsertMany or MongoOperation.UpdateOne or MongoOperation.UpdateMany or MongoOperation.DeleteOne
                        or MongoOperation.DeleteMany or MongoOperation.Bulk;

    /// <summary>
    /// Whether a filter matches every document: empty, "{}" or an object without fields. A filter that is not strict JSON (for
    /// example shell syntax) counts as not empty; the driver parses it later.
    /// </summary>
    public static bool IsEmptyFilter(string filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
            return true;

        try
        {
            using var document = JsonDocument.Parse(filter);

            return document.RootElement.ValueKind == JsonValueKind.Object && !document.RootElement.EnumerateObject().Any();
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether a pipeline writes ($out or $merge). Pipelines that are not strict JSON are checked by text, so a read-only
    /// connection never runs one that might write.
    /// </summary>
    public static bool PipelineWrites(string pipeline)
    {
        if (string.IsNullOrWhiteSpace(pipeline))
            return false;

        try
        {
            using var document = JsonDocument.Parse(pipeline);

            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return false;

            return document.RootElement.EnumerateArray()
                                       .Where(stage => stage.ValueKind == JsonValueKind.Object)
                                       .SelectMany(stage => stage.EnumerateObject())
                                       .Any(p => p.Name is "$out" or "$merge");
        }
        catch (JsonException)
        {
            return pipeline.Contains("$out", StringComparison.Ordinal) || pipeline.Contains("$merge", StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// The write models of a Bulk job: kind and its JSON body. Throws for anything that is not a list of known models.
    /// </summary>
    public static List<(string Kind, string Body)> ParseBulkOperations(string operations)
    {
        if (string.IsNullOrWhiteSpace(operations))
            throw new PermanentJobException("Operations is required for Bulk.");

        JsonDocument document;

        try
        {
            document = JsonDocument.Parse(operations);
        }
        catch (JsonException ex)
        {
            throw new PermanentJobException($"Operations is not valid JSON: {ex.Message}", ex);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                throw new PermanentJobException("Operations must be a JSON array.");

            var result = new List<(string, string)>();

            foreach (var item in document.RootElement.EnumerateArray())
            {
                var properties = item.ValueKind == JsonValueKind.Object ? item.EnumerateObject().ToList() : [];

                if (properties.Count != 1 || !BulkKinds.Contains(properties[0].Name) || properties[0].Value.ValueKind != JsonValueKind.Object)
                    throw new PermanentJobException($"Operation {result.Count + 1} must be an object with exactly one of: {string.Join(", ", BulkKinds)}.");

                result.Add((properties[0].Name, properties[0].Value.GetRawText()));
            }

            if (result.Count == 0)
                throw new PermanentJobException("Operations is empty.");

            return result;
        }
    }

    /// <summary>
    /// Filter of a bulk write model body, or null.
    /// </summary>
    public static string BulkFilter(string body)
    {
        using var document = JsonDocument.Parse(body);

        return document.RootElement.TryGetProperty("filter", out var filter) ? filter.GetRawText() : null;
    }

    /// <summary>
    /// Checks everything about a MongoDB job that can be checked before connecting: required fields, read-only, confirmation,
    /// empty filters and the bulk size.
    /// </summary>
    public static void EnsureAllowed(MongoJobData data, MongoConnectionConfig config, string connectionName, int maxAffected)
    {
        if (string.IsNullOrWhiteSpace(data.Collection))
            throw new PermanentJobException("Collection is required.");

        if (IsWrite(data.Operation) || (data.Operation == MongoOperation.Aggregate && PipelineWrites(data.Pipeline)))
            NoSqlRules.EnsureWritable(config, connectionName, data.Operation == MongoOperation.Aggregate ? "an aggregation with $out or $merge" : data.Operation.ToString());

        switch (data.Operation)
        {
            case MongoOperation.Aggregate when string.IsNullOrWhiteSpace(data.Pipeline):
                throw new PermanentJobException("Pipeline is required for Aggregate.");

            case MongoOperation.InsertMany when string.IsNullOrWhiteSpace(data.Documents):
                throw new PermanentJobException("Documents is required for InsertMany.");

            case MongoOperation.UpdateOne or MongoOperation.UpdateMany when string.IsNullOrWhiteSpace(data.Update):
                throw new PermanentJobException($"Update is required for {data.Operation}.");
        }

        if (data.Operation is MongoOperation.UpdateMany or MongoOperation.DeleteOne or MongoOperation.DeleteMany && !data.ConfirmDestructive)
            throw new PermanentJobException($"{data.Operation} needs ConfirmDestructive = true.");

        if (data.Operation is MongoOperation.UpdateOne or MongoOperation.UpdateMany or MongoOperation.DeleteOne or MongoOperation.DeleteMany
            && IsEmptyFilter(data.Filter) && !data.AllowEmptyFilter)
            throw new PermanentJobException($"{data.Operation} with an empty filter targets the whole collection: set AllowEmptyFilter = true to allow it.");

        if (data.Operation == MongoOperation.Bulk)
        {
            var operations = ParseBulkOperations(data.Operations);

            if (operations.Count > maxAffected)
                throw new PermanentJobException($"Bulk has {operations.Count} operations, over the limit of {maxAffected}.");

            if (operations.Any(o => o.Kind is "deleteOne" or "deleteMany" or "updateMany") && !data.ConfirmDestructive)
                throw new PermanentJobException("Bulk with deleteOne, deleteMany or updateMany needs ConfirmDestructive = true.");

            if (!data.AllowEmptyFilter && operations.Any(o => o.Kind != "insertOne" && IsEmptyFilter(BulkFilter(o.Body))))
                throw new PermanentJobException("A bulk operation has an empty filter (whole collection): set AllowEmptyFilter = true to allow it.");
        }
    }
}

/// <summary>
/// Key handling of Redis jobs.
/// </summary>
public static class RedisRules
{
    /// <summary>
    /// Whether an operation changes data.
    /// </summary>
    public static bool IsWrite(RedisOperation operation)
        => operation is RedisOperation.Set or RedisOperation.Delete or RedisOperation.DeleteByPattern or RedisOperation.ListPush
                        or RedisOperation.ListPop or RedisOperation.Publish;

    /// <summary>
    /// The full key: the connection's prefix and the job's key.
    /// </summary>
    public static string ApplyPrefix(string prefix, string key)
    {
        if (string.IsNullOrEmpty(key))
            throw new PermanentJobException("Key is required.");

        return (prefix ?? string.Empty) + key;
    }

    /// <summary>
    /// The key as the job sees it: without the connection's prefix.
    /// </summary>
    public static string StripPrefix(string prefix, string key)
        => !string.IsNullOrEmpty(prefix) && key.StartsWith(prefix, StringComparison.Ordinal) ? key[prefix.Length..] : key;

    /// <summary>
    /// The full pattern: the prefix, with its glob characters escaped, and the job's pattern.
    /// </summary>
    public static string ApplyPrefixToPattern(string prefix, string pattern)
    {
        if (string.IsNullOrEmpty(pattern))
            throw new PermanentJobException("Pattern is required.");

        if (string.IsNullOrEmpty(prefix))
            return pattern;

        var escaped = new StringBuilder();

        foreach (var c in prefix)
        {
            if (c is '*' or '?' or '[' or ']' or '\\')
                escaped.Append('\\');

            escaped.Append(c);
        }

        return escaped + pattern;
    }

    /// <summary>
    /// Whether a pattern matches every key: only * characters.
    /// </summary>
    public static bool IsMatchAll(string pattern) => !string.IsNullOrEmpty(pattern) && pattern.All(c => c == '*');

    /// <summary>
    /// Checks a Redis job before connecting.
    /// </summary>
    public static void EnsureAllowed(RedisJobData data, RedisConnectionConfig config, string connectionName)
    {
        if (IsWrite(data.Operation))
            NoSqlRules.EnsureWritable(config, connectionName, data.Operation.ToString());

        if (data.Database >= 0 && data.Database != config.Database && !config.AllowDatabaseSelection)
            throw new PermanentJobException($"Connection '{connectionName}' only allows database {config.Database}.");

        switch (data.Operation)
        {
            case RedisOperation.Get when string.IsNullOrEmpty(data.Key) && data.Keys is not { Count: > 0 }:
            case RedisOperation.Delete when string.IsNullOrEmpty(data.Key) && data.Keys is not { Count: > 0 }:
                throw new PermanentJobException($"{data.Operation} needs Key or Keys.");

            case RedisOperation.Set or RedisOperation.ListPop or RedisOperation.ListRange when string.IsNullOrEmpty(data.Key):
                throw new PermanentJobException($"{data.Operation} needs Key.");

            case RedisOperation.Set when data.Value == null:
                throw new PermanentJobException("Set needs Value.");

            case RedisOperation.ListPush when string.IsNullOrEmpty(data.Key) || (data.Value == null && data.Values is not { Count: > 0 }):
                throw new PermanentJobException("ListPush needs Key and Value or Values.");

            case RedisOperation.Publish when string.IsNullOrEmpty(data.Channel) || data.Message == null:
                throw new PermanentJobException("Publish needs Channel and Message.");

            case RedisOperation.Keys when string.IsNullOrEmpty(data.Pattern):
                throw new PermanentJobException("Keys needs Pattern.");

            case RedisOperation.DeleteByPattern:
                if (string.IsNullOrEmpty(data.Pattern))
                    throw new PermanentJobException("DeleteByPattern needs Pattern.");

                if (!data.ConfirmDelete)
                    throw new PermanentJobException("DeleteByPattern needs ConfirmDelete = true.");

                if (IsMatchAll(data.Pattern) && !data.AllowMatchAll)
                    throw new PermanentJobException($"Pattern '{data.Pattern}' matches every key{(string.IsNullOrEmpty(config.KeyPrefix) ? "" : " under the connection's prefix")}: set AllowMatchAll = true to allow it.");
                break;
        }

        if (data.Operation == RedisOperation.ListPop && data.Count <= 0)
            throw new PermanentJobException("ListPop needs a positive Count.");

        if (data.TtlSeconds < 0)
            throw new PermanentJobException("TtlSeconds cannot be negative.");
    }
}
