namespace Milvaion.Domain.Enums;

/// <summary>
/// How often a budget starts again. Periods are calendar periods in UTC.
/// </summary>
public enum AiBudgetPeriod
{
    /// <summary>Every day.</summary>
    Daily = 0,

    /// <summary>On the first day of every month.</summary>
    Monthly = 1
}

/// <summary>
/// What happens when a budget is reached.
/// </summary>
public enum AiBudgetAction
{
    /// <summary>An alert is sent, calls go on.</summary>
    Warn = 0,

    /// <summary>An alert is sent and new calls are refused.</summary>
    Stop = 1
}
