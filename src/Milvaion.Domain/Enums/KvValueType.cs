namespace Milvaion.Domain.Enums;

/// <summary>
/// JSON type of a key/value store value.
/// </summary>
public enum KvValueType : byte
{
    /// <summary>JSON null.</summary>
    Null,

    /// <summary>A text.</summary>
    String,

    /// <summary>A number.</summary>
    Number,

    /// <summary>true or false.</summary>
    Boolean,

    /// <summary>An object.</summary>
    Object,

    /// <summary>An array.</summary>
    Array,
}
