namespace Fulow.Application.Utils.Models.Options;

/// <summary>
/// Configuration options for FailedOccurrenceHandlerService.
/// </summary>
public class FailedOccurrenceHandlerOptions : BackgroundServiceOptions
{
    /// <summary>
    /// Section key in configuration files.
    /// </summary>
    public const string SectionKey = "FulowConfig:FailedOccurrenceHandler";
}
