namespace Fulow.Application.Utils.Models.Options;

/// <summary>
/// Configuration options for WorkerAutoDiscoveryService.
/// </summary>
public class WorkerAutoDiscoveryOptions : BackgroundServiceOptions
{
    /// <summary>
    /// Section key in configuration files.
    /// </summary>
    public const string SectionKey = "FulowConfig:WorkerAutoDiscovery";
}
