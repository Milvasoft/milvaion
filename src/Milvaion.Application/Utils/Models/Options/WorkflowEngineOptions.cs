namespace Milvaion.Application.Utils.Models.Options;

/// <summary>
/// Configuration options for the Workflow Engine background service.
/// </summary>
public class WorkflowEngineOptions : BackgroundServiceOptions
{
    /// <summary>
    /// Configuration section key.
    /// </summary>
    public const string SectionKey = "MilvaionConfig:WorkflowEngine";

    /// <summary>
    /// How long an instance waits for a signal before it looks for runs that are due. Default: 5 seconds.
    /// </summary>
    public int PollingIntervalSeconds { get; set; } = 5;

    /// <summary>
    /// How often an instance looks for runs that nobody has looked at for this long, and takes over the runs of
    /// instances whose claim expired.
    /// </summary>
    public int SweepIntervalSeconds { get; set; } = 30;

    /// <summary>
    /// How long a claim on a run lasts. An instance that stops without releasing its runs blocks them this long.
    /// </summary>
    public int ClaimSeconds { get; set; } = 60;

    /// <summary>
    /// Most runs an instance works on in one pass.
    /// </summary>
    public int BatchSize { get; set; } = 100;
}
