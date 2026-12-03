namespace Milvaion.ChaosTests.Infrastructure;

/// <summary>
/// Polling with a deadline instead of fixed sleeps. A condition that throws counts as not met yet: during an outage the
/// database or the API is expected to refuse.
/// </summary>
public static class Wait
{
    public static async Task UntilAsync(Func<Task<bool>> condition, TimeSpan timeout, Func<string> describe, Func<string> failFast = null, TimeSpan? interval = null)
    {
        var deadline = DateTime.UtcNow + timeout;
        Exception last = null;

        while (true)
        {
            try
            {
                if (await condition())
                    return;

                last = null;
            }
            catch (Exception ex)
            {
                last = ex;
            }

            var fatal = failFast?.Invoke();

            if (fatal != null)
                throw new InvalidOperationException(fatal);

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"Timed out after {timeout.TotalSeconds:F0}s waiting for {describe()}" + (last != null ? $"{Environment.NewLine}Last error: {last.Message}" : ""));

            await Task.Delay(interval ?? TimeSpan.FromMilliseconds(250));
        }
    }

    public static Task UntilAsync(Func<bool> condition, TimeSpan timeout, Func<string> describe)
        => UntilAsync(() => Task.FromResult(condition()), timeout, describe);
}
