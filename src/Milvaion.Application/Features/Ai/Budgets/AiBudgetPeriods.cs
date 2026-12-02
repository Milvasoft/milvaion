namespace Milvaion.Application.Features.Ai.Budgets;

/// <summary>
/// Budget periods.
/// </summary>
public static class AiBudgetPeriods
{
    /// <summary>
    /// Start (UTC) of the period <paramref name="utcNow"/> is in.
    /// </summary>
    public static DateTime StartOf(AiBudgetPeriod period, DateTime utcNow) => period == AiBudgetPeriod.Daily
        ? new DateTime(utcNow.Year, utcNow.Month, utcNow.Day, 0, 0, 0, DateTimeKind.Utc)
        : new DateTime(utcNow.Year, utcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc);
}
