namespace Milvaion.Domain.Enums;

/// <summary>
/// The window a rate limit counts in. The window is fixed: it starts at the whole second, minute, hour or day (UTC).
/// </summary>
public enum RateLimitWindow
{
    /// <summary>One second.</summary>
    Second = 0,

    /// <summary>One minute.</summary>
    Minute = 1,

    /// <summary>One hour.</summary>
    Hour = 2,

    /// <summary>One day, from midnight UTC.</summary>
    Day = 3,
}
