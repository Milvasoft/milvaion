using Milvaion.Application.KeyValue;
using System.Linq.Expressions;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Milvaion.Application.Dtos.KvDtos;

/// <summary>
/// A key/value store entry with its value.
/// </summary>
public class KvEntryDto
{
    /// <summary>Id of the entry.</summary>
    public Guid Id { get; set; }

    /// <summary>Namespace of the key.</summary>
    public string Namespace { get; set; }

    /// <summary>The key.</summary>
    public string Key { get; set; }

    /// <summary>The value.</summary>
    public JsonNode Value { get; set; }

    /// <summary>JSON type of the value.</summary>
    public KvValueType ValueType { get; set; }

    /// <summary>Size of the value in bytes.</summary>
    public int Size { get; set; }

    /// <summary>When it expires; null when it does not.</summary>
    public DateTime? ExpiresAt { get; set; }

    /// <summary>Version, raised by every write. Send it back as the expected version to write only if nobody else did.</summary>
    public long Version { get; set; }

    /// <summary>Who wrote it last.</summary>
    public string UpdatedBy { get; set; }

    /// <summary>When it was written last.</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>When it was created.</summary>
    public DateTime? CreatedAt { get; set; }

    /// <summary>
    /// The entry as returned.
    /// </summary>
    public static KvEntryDto From(KvEntry entry) => entry == null ? null : new KvEntryDto
    {
        Id = entry.Id,
        Namespace = entry.Namespace,
        Key = entry.Key,
        Value = KvRules.Parse(entry.Value),
        ValueType = entry.ValueType,
        Size = entry.Size,
        ExpiresAt = entry.ExpiresAt,
        Version = entry.Version,
        UpdatedBy = entry.UpdatedBy,
        UpdatedAt = entry.LastModificationDate ?? entry.CreationDate,
        CreatedAt = entry.CreationDate,
    };
}

/// <summary>
/// A key/value store entry as listed: the start of the value only.
/// </summary>
public class KvEntryListDto : MilvaionBaseDto<Guid>
{
    /// <summary>Namespace of the key.</summary>
    public string Namespace { get; set; }

    /// <summary>The key.</summary>
    public string Key { get; set; }

    /// <summary>The value as JSON, cut to 200 characters by the handler.</summary>
    public string ValuePreview { get; set; }

    /// <summary>JSON type of the value.</summary>
    public KvValueType ValueType { get; set; }

    /// <summary>Size of the value in bytes.</summary>
    public int Size { get; set; }

    /// <summary>When it expires; null when it does not.</summary>
    public DateTime? ExpiresAt { get; set; }

    /// <summary>Version.</summary>
    public long Version { get; set; }

    /// <summary>Who wrote it last.</summary>
    public string UpdatedBy { get; set; }

    /// <summary>When it was written last.</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>
    /// Projection from the entity. Values up to 2 KB are read whole and cut in memory.
    /// </summary>
    [JsonIgnore]
    [Milvasoft.Attributes.Annotations.ExcludeFromMetadata]
    public static Expression<Func<KvEntry, KvEntryListDto>> Projection { get; } = e => new KvEntryListDto
    {
        Id = e.Id,
        Namespace = e.Namespace,
        Key = e.Key,
        ValuePreview = e.Size <= 2048 ? e.Value : null,
        ValueType = e.ValueType,
        Size = e.Size,
        ExpiresAt = e.ExpiresAt,
        Version = e.Version,
        UpdatedBy = e.UpdatedBy,
        UpdatedAt = e.LastModificationDate ?? e.CreationDate,
    };
}
