using Milvaion.Application.KeyValue;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Workflows;

/// <summary>
/// What a KV node does, with its expressions evaluated when it starts.
/// </summary>
public sealed record WorkflowKvRequest
{
    /// <summary>get, set, increment, decrement, multiply, divide or delete.</summary>
    public string Operation { get; init; }

    /// <summary>Namespace; <c>default</c> when empty.</summary>
    public string Namespace { get; init; }

    /// <summary>The key.</summary>
    public string Key { get; init; }

    /// <summary>The value a set writes.</summary>
    public JsonNode Value { get; init; }

    /// <summary>The amount of an arithmetic operation: what an increment adds, a decrement subtracts, a multiply multiplies by and a divide divides by.</summary>
    public decimal By { get; init; } = 1;

    /// <summary>Seconds until the entry expires.</summary>
    public long? TtlSeconds { get; init; }

    /// <summary>Write or delete only at this version; 0 for only if absent.</summary>
    public long? ExpectedVersion { get; init; }

    /// <summary>Whether a get of a missing key fails the node instead of returning <c>exists: false</c>.</summary>
    public bool FailIfMissing { get; init; }
}

/// <summary>
/// The KV node: reads, sets, calculates with (increment, decrement, multiply, divide) or deletes a value of the project's key/value store inside the engine.
/// </summary>
/// <remarks>
/// <para>Config: <c>operation</c> (get, set, increment, decrement, multiply, divide or delete), <c>key</c>, optional
/// <c>namespace</c>, <c>value</c> (set), <c>by</c> (the amount of the arithmetic operations, default 1; a divide by 0 is
/// refused), <c>ttlSeconds</c> (set and the arithmetic operations), <c>expectedVersion</c> (set and delete)
/// and <c>failIfMissing</c> (get). Every text may hold expressions.</para>
/// <para>The result is <c>{ exists, namespace, key, value, version }</c>: <c>steps.k.result.value</c> is the value. It leaves by
/// <c>success</c>; a failure (a version conflict, a missing key with <c>failIfMissing</c>) by <c>error</c> when that port
/// has an edge, otherwise it fails the run like a failed task.</para>
/// <para>The operation runs when the node starts and its outcome is recorded at once. When the engine pass that ran it
/// cannot be saved the node runs again on the next pass, so an arithmetic operation may apply twice after such a failure.</para>
/// </remarks>
public static class WorkflowKvNodes
{
    /// <summary>The operations.</summary>
    public static readonly string[] Operations = ["get", "set", "increment", "decrement", "multiply", "divide", "delete"];

    /// <summary>The arithmetic operation of an operation name, or null when it is not one.</summary>
    public static KvArithmetic? ArithmeticOf(string operation) => operation switch
    {
        "increment" => KvArithmetic.Add,
        "decrement" => KvArithmetic.Subtract,
        "multiply" => KvArithmetic.Multiply,
        "divide" => KvArithmetic.Divide,
        _ => null,
    };

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Checks the configuration of a KV node.
    /// </summary>
    /// <exception cref="FormatException">It is not valid. The message says where.</exception>
    public static void Validate(JsonObject config)
    {
        var operation = ReadText(config?["operation"])?.Trim().ToLowerInvariant();

        if (!Operations.Contains(operation))
            throw new FormatException($"Config.operation: Use {string.Join(", ", Operations)}.");

        var key = ReadText(config["key"]);

        if (string.IsNullOrWhiteSpace(key))
            throw new FormatException("Config.key: A KV node needs a key.");

        // A key or namespace without expressions is checked now; one made by an expression when the node runs.
        if (!WorkflowTemplates.Parse(key, "Config.key").HasExpressions && !KvRules.IsValid(null, key))
            throw new FormatException("Config.key: A key is 1 to 200 letters, digits, '.', '_', '-', ':', '/' or '@' and starts with a letter or digit.");

        if (ReadText(config["namespace"]) is { } ns && !WorkflowTemplates.Parse(ns, "Config.namespace").HasExpressions && !KvRules.IsValid(ns, "k"))
            throw new FormatException("Config.namespace: A namespace is 1 to 100 lower-case letters, digits, '.', '-' or '_' and starts with a letter or digit.");

        if (operation == "set" && !config.ContainsKey("value"))
            throw new FormatException("Config.value: A set needs a value.");

        CheckNumber(config["ttlSeconds"], "Config.ttlSeconds", 0, KvRules.MaxTtlSeconds);
        CheckNumber(config["expectedVersion"], "Config.expectedVersion", 0, long.MaxValue);
        CheckNumber(config["by"], "Config.by", -1_000_000_000_000m, 1_000_000_000_000m);

        if (operation == "divide" && config["by"] is JsonNode by && by.GetValueKind() != JsonValueKind.String && ReadDecimal(by, "Config.by") == 0)
            throw new FormatException("Config.by: A number cannot be divided by 0.");

        // Every text is a template; parsing them reports malformed expressions now rather than at run time.
        WorkflowTemplates.Find(config, "Config");
    }

    /// <summary>
    /// The request of a node, with its expressions evaluated.
    /// </summary>
    /// <exception cref="FormatException">An expression cannot be evaluated or a value is out of range.</exception>
    public static WorkflowKvRequest CreateRequest(JsonObject config, WorkflowExpressionContext context, DateTimeOffset now)
    {
        var evaluated = WorkflowTemplates.Evaluate(config ?? [], "Config", context, now) as JsonObject ?? [];

        var request = new WorkflowKvRequest
        {
            Operation = ReadText(evaluated["operation"])?.Trim().ToLowerInvariant(),
            Namespace = ReadText(evaluated["namespace"]),
            Key = ReadScalar(evaluated["key"]),
            Value = ReadValue(config?["value"], evaluated["value"]),
            By = ReadDecimal(evaluated["by"], "Config.by") ?? 1,
            TtlSeconds = ReadLong(evaluated["ttlSeconds"], "Config.ttlSeconds", 0, KvRules.MaxTtlSeconds),
            ExpectedVersion = ReadLong(evaluated["expectedVersion"], "Config.expectedVersion", 0, long.MaxValue),
            FailIfMissing = evaluated["failIfMissing"] is JsonValue flag && flag.GetValueKind() == JsonValueKind.True,
        };

        if (!Operations.Contains(request.Operation))
            throw new FormatException($"Config.operation: Use {string.Join(", ", Operations)}.");

        return request;
    }

    /// <summary>The request as stored with the step run.</summary>
    public static string Serialize(WorkflowKvRequest request) => JsonSerializer.Serialize(request, _json);

    /// <summary>A stored request; null when the text is not one.</summary>
    public static WorkflowKvRequest Read(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonSerializer.Deserialize<WorkflowKvRequest>(json, _json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Runs the request against the store and returns the outcome of the node.
    /// </summary>
    public static async Task<WorkflowNodeOutcome> ExecuteAsync(IKvStore store, int projectId, WorkflowKvRequest request, string updatedBy, DateTime at, CancellationToken cancellationToken)
    {
        if (request == null)
            return Failed(at, "The KV node could not read its request.");

        KvResult result = request.Operation switch
        {
            "get" => await store.GetAsync(projectId, request.Namespace, request.Key, cancellationToken),
            "set" => await store.SetAsync(projectId, new KvWrite
            {
                Namespace = request.Namespace,
                Key = request.Key,
                Value = request.Value,
                TtlSeconds = request.TtlSeconds,
                ExpectedVersion = request.ExpectedVersion,
                UpdatedBy = updatedBy,
            }, cancellationToken),
            "increment" or "decrement" or "multiply" or "divide" => await store.CalculateAsync(projectId, request.Namespace, request.Key, ArithmeticOf(request.Operation).Value, request.By, request.TtlSeconds, updatedBy, cancellationToken),
            "delete" => await store.DeleteAsync(projectId, request.Namespace, request.Key, request.ExpectedVersion, cancellationToken),
            _ => new KvResult(KvOutcome.Invalid, null, $"Unknown operation '{request.Operation}'."),
        };

        switch (result.Outcome)
        {
            case KvOutcome.Ok:
                // A delete reports what was there; the key no longer exists.
                return Completed(at, request, result.Entry, exists: request.Operation != "delete");

            case KvOutcome.NotFound when !(request.Operation == "get" && request.FailIfMissing):
                return Completed(at, request, null, exists: false);

            default:
                return Failed(at, $"KV {request.Operation} of '{request.Key}' failed: {result.Message}");
        }
    }

    private static WorkflowNodeOutcome Completed(DateTime at, WorkflowKvRequest request, KvEntry entry, bool exists)
    {
        var result = new JsonObject
        {
            ["exists"] = exists,
            ["namespace"] = entry?.Namespace ?? (string.IsNullOrWhiteSpace(request.Namespace) ? KvRules.DefaultNamespace : request.Namespace.Trim().ToLowerInvariant()),
            ["key"] = entry?.Key ?? request.Key,
            ["value"] = exists && entry != null ? KvRules.Parse(entry.Value) : null,
            ["version"] = entry?.Version,
        };

        return new WorkflowNodeOutcome(WorkflowStepStatus.Completed, WorkflowRunPlanner.SuccessPort, at, Result: result.ToJsonString());
    }

    private static WorkflowNodeOutcome Failed(DateTime at, string error) => new(WorkflowStepStatus.Failed, At: at, Error: error);

    private static string ReadText(JsonNode node) => node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    // A key made by an expression may be a number (an id); it is used as text.
    private static string ReadScalar(JsonNode node) => node is JsonValue value
        ? value.GetValueKind() switch
        {
            JsonValueKind.String => value.GetValue<string>(),
            JsonValueKind.Number => value.ToJsonString(),
            _ => null,
        }
        : null;

    private static decimal? ReadDecimal(JsonNode node, string path)
    {
        if (node == null || node.GetValueKind() == JsonValueKind.Null)
            return null;

        var text = node.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : node.ToJsonString();

        if (string.IsNullOrWhiteSpace(text))
            return null;

        return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number
            : throw new FormatException($"{path}: '{text}' is not a number.");
    }

    // The value of a set. Text written in the configuration without an expression is read as JSON when it is JSON, so
    // 42 stays a number and {"a":1} an object, as the API's own set does; text that is not JSON is stored as text. A
    // value made by an expression keeps what the expression returned.
    private static JsonNode ReadValue(JsonNode raw, JsonNode evaluated)
    {
        if (raw is JsonValue value && value.GetValueKind() == JsonValueKind.String && evaluated is JsonValue result && result.GetValueKind() == JsonValueKind.String)
        {
            var text = value.GetValue<string>();

            if (!text.Contains("{{", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(text))
            {
                try
                {
                    return JsonNode.Parse(text.Trim());
                }
                catch (JsonException)
                {
                    // Plain text.
                }
            }
        }

        return evaluated?.DeepClone();
    }

    // A whole number in a range; a value past it (1e30) is refused with the field's name instead of overflowing.
    private static long? ReadLong(JsonNode node, string path, long min, long max)
    {
        var number = ReadDecimal(node, path);

        if (number == null)
            return null;

        if (number < min || number > max)
            throw new FormatException($"{path}: Use a number between {min.ToString(CultureInfo.InvariantCulture)} and {max.ToString(CultureInfo.InvariantCulture)}.");

        return (long)decimal.Truncate(number.Value);
    }

    private static void CheckNumber(JsonNode node, string path, decimal min, decimal max)
    {
        // An expression is checked when it is evaluated.
        if (node == null || node.GetValueKind() is JsonValueKind.Null || node.GetValueKind() == JsonValueKind.String && node.GetValue<string>().Contains("{{", StringComparison.Ordinal))
            return;

        var number = ReadDecimal(node, path);

        if (number < min || number > max)
            throw new FormatException($"{path}: Use a number between {min.ToString(CultureInfo.InvariantCulture)} and {max.ToString(CultureInfo.InvariantCulture)}.");
    }
}
