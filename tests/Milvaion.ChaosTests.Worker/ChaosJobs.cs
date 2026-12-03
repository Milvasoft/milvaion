using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using System.Text.Json;

namespace Milvaion.ChaosTests.Worker;

/// <summary>
/// Job data of the chaos jobs.
/// </summary>
public class ChaosJobData
{
    /// <summary>How long the body runs.</summary>
    public int DurationMs { get; set; } = 1000;

    /// <summary>Interval of the log lines the body writes while it runs.</summary>
    public int TickMs { get; set; } = 500;

    internal static ChaosJobData Read(IJobContext context)
    {
        var json = context.Job.JobData;

        if (string.IsNullOrWhiteSpace(json))
            return new ChaosJobData();

        return JsonSerializer.Deserialize<ChaosJobData>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new ChaosJobData();
    }
}

/// <summary>
/// Runs for <see cref="ChaosJobData.DurationMs"/>, logging a tick every <see cref="ChaosJobData.TickMs"/>, and honours
/// cancellation. Its start and its finish go to the ledger.
/// </summary>
public class ChaosJob : IAsyncJob
{
    public async Task ExecuteAsync(IJobContext context)
    {
        var data = ChaosJobData.Read(context);

        Ledger.Start(context.OccurrenceId);
        context.LogInformation($"chaos body started in process {Environment.ProcessId}");

        var deadline = DateTime.UtcNow.AddMilliseconds(data.DurationMs);
        var tick = 0;

        while (DateTime.UtcNow < deadline)
        {
            var wait = TimeSpan.FromMilliseconds(Math.Min(data.TickMs, Math.Max(1, (deadline - DateTime.UtcNow).TotalMilliseconds)));

            await Task.Delay(wait, context.CancellationToken);

            context.LogInformation($"tick {++tick}");
        }

        context.LogInformation("chaos body finished");
        Ledger.Finish(context.OccurrenceId);
    }
}

/// <summary>
/// Always throws. Every attempt goes to the ledger.
/// </summary>
public class ChaosFailingJob : IAsyncJob
{
    public Task ExecuteAsync(IJobContext context)
    {
        Ledger.Start(context.OccurrenceId);
        context.LogInformation("chaos failing body started");

        throw new InvalidOperationException("Chaos failure: this job always fails");
    }
}

/// <summary>
/// Ignores cancellation: it keeps running past its timeout, like a body stuck in a call that takes no token.
/// </summary>
public class ChaosHangJob : IAsyncJob
{
    public async Task ExecuteAsync(IJobContext context)
    {
        var data = ChaosJobData.Read(context);

        Ledger.Start(context.OccurrenceId);
        context.LogInformation("chaos hang body started");

        // No token on purpose.
        await Task.Delay(data.DurationMs, CancellationToken.None);

        Ledger.Finish(context.OccurrenceId);
    }
}
