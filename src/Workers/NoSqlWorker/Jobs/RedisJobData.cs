using Milvasoft.Milvaion.Sdk.Worker.Attributes;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace NoSqlWorker.Jobs;

/// <summary>
/// Redis operations.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RedisOperation
{
    /// <summary>Get the string value of Key, or of every key in Keys.</summary>
    Get,

    /// <summary>Set Key to Value, with an optional TTL and condition.</summary>
    Set,

    /// <summary>Delete Key and/or the keys in Keys.</summary>
    Delete,

    /// <summary>Delete every key matching Pattern. Needs ConfirmDelete; limited by MaxKeys.</summary>
    DeleteByPattern,

    /// <summary>Push Values (or Value) onto the list at Key.</summary>
    ListPush,

    /// <summary>Pop Count items from the list at Key.</summary>
    ListPop,

    /// <summary>Read items Start..Stop of the list at Key.</summary>
    ListRange,

    /// <summary>Publish Message on Channel.</summary>
    Publish,

    /// <summary>Scan the keys matching Pattern (SCAN, not KEYS).</summary>
    Keys
}

/// <summary>
/// Condition of a Set.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RedisSetCondition
{
    /// <summary>Always set.</summary>
    Always,

    /// <summary>Only when the key does not exist (NX).</summary>
    IfNotExists,

    /// <summary>Only when the key exists (XX).</summary>
    IfExists
}

/// <summary>
/// End of a list.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RedisListSide
{
    /// <summary>Head (LPUSH/LPOP).</summary>
    Left,

    /// <summary>Tail (RPUSH/RPOP).</summary>
    Right
}

/// <summary>
/// Job data of <see cref="RedisJob"/>. Keys are relative to the connection's KeyPrefix.
/// </summary>
public class RedisJobData
{
    /// <summary>
    /// Connection alias from the worker configuration (NoSqlWorker:Redis).
    /// </summary>
    [Required]
    [Description("Redis connection alias (configured in the worker's appsettings.json)")]
    [DynamicEnum(NoSqlConfigKeys.Redis)]
    public string Connection { get; set; }

    /// <summary>
    /// Operation to run.
    /// </summary>
    [DefaultValue(RedisOperation.Get)]
    [Description("Get, Set, Delete, DeleteByPattern, ListPush, ListPop, ListRange, Publish or Keys")]
    public RedisOperation Operation { get; set; } = RedisOperation.Get;

    /// <summary>
    /// Database number. -1 uses the connection's.
    /// </summary>
    [DefaultValue(-1)]
    [Description("Database number (-1 = the connection's)")]
    public int Database { get; set; } = -1;

    /// <summary>
    /// Key the operation works on.
    /// </summary>
    [Description("Key (Get, Set, Delete, ListPush, ListPop, ListRange)")]
    public string Key { get; set; }

    /// <summary>
    /// Get/Delete: several keys.
    /// </summary>
    [Description("Get/Delete: several keys")]
    public List<string> Keys { get; set; }

    /// <summary>
    /// Set/ListPush: value. JSON objects are stored as their JSON text.
    /// </summary>
    [Description("Set/ListPush: value (JSON is stored as text)")]
    [JsonConverter(typeof(RawJsonStringConverter))]
    public string Value { get; set; }

    /// <summary>
    /// ListPush: several values, pushed in order.
    /// </summary>
    [Description("ListPush: several values, pushed in order")]
    public List<string> Values { get; set; }

    /// <summary>
    /// Set/ListPush: time to live in seconds. 0 keeps no expiry (Set) or leaves it unchanged (ListPush).
    /// </summary>
    [DefaultValue(0)]
    [Description("Set/ListPush: time to live in seconds (0 = none)")]
    public int TtlSeconds { get; set; }

    /// <summary>
    /// Set: condition.
    /// </summary>
    [DefaultValue(RedisSetCondition.Always)]
    [Description("Set: Always, IfNotExists (NX) or IfExists (XX)")]
    public RedisSetCondition Condition { get; set; } = RedisSetCondition.Always;

    /// <summary>
    /// ListPush/ListPop: end of the list.
    /// </summary>
    [DefaultValue(RedisListSide.Right)]
    [Description("ListPush/ListPop: Left (head) or Right (tail)")]
    public RedisListSide Side { get; set; } = RedisListSide.Right;

    /// <summary>
    /// ListPop: number of items.
    /// </summary>
    [DefaultValue(1)]
    [Description("ListPop: number of items to pop")]
    public int Count { get; set; } = 1;

    /// <summary>
    /// ListRange: first index (0-based, negative counts from the end).
    /// </summary>
    [DefaultValue(0)]
    [Description("ListRange: first index (negative counts from the end)")]
    public long Start { get; set; }

    /// <summary>
    /// ListRange: last index, inclusive (-1 is the last item).
    /// </summary>
    [DefaultValue(-1)]
    [Description("ListRange: last index, inclusive (-1 = last)")]
    public long Stop { get; set; } = -1;

    /// <summary>
    /// Keys/DeleteByPattern: glob-style pattern, for example "session:*".
    /// </summary>
    [Description("Keys/DeleteByPattern: pattern, e.g. session:*")]
    public string Pattern { get; set; }

    /// <summary>
    /// Publish: channel.
    /// </summary>
    [Description("Publish: channel")]
    public string Channel { get; set; }

    /// <summary>
    /// Publish: message. JSON objects are sent as their JSON text.
    /// </summary>
    [Description("Publish: message (JSON is sent as text)")]
    [JsonConverter(typeof(RawJsonStringConverter))]
    public string Message { get; set; }

    /// <summary>
    /// Must be true for DeleteByPattern.
    /// </summary>
    [DefaultValue(false)]
    [Description("Required for DeleteByPattern")]
    public bool ConfirmDelete { get; set; }

    /// <summary>
    /// DeleteByPattern: allow a pattern that matches every key ("*").
    /// </summary>
    [DefaultValue(false)]
    [Description("DeleteByPattern: allow a match-everything pattern such as *")]
    public bool AllowMatchAll { get; set; }

    /// <summary>
    /// Keys/DeleteByPattern/Delete: most keys to return or delete. DeleteByPattern fails without deleting anything when more
    /// match. Capped by the worker.
    /// </summary>
    [DefaultValue(100)]
    [Description("Keys/Delete/DeleteByPattern: maximum keys. DeleteByPattern deletes nothing if more match")]
    public int MaxKeys { get; set; } = 100;

    /// <summary>
    /// Optional credentials that replace the connection's.
    /// </summary>
    [Description("Optional user name/password replacing the connection's. Use secret references")]
    public NoSqlCredentials Credentials { get; set; }
}
