namespace Milvaion.Application.Utils.Models.Options;

/// <summary>
/// How the dashboard is hosted. See <c>MilvaionConfig:Ui</c>.
/// </summary>
public class UiHostingOptions
{
    /// <summary>
    /// True (the default) to serve the dashboard from this process: its files, the SPA fallback and /config.js.
    /// False when the dashboard is hosted elsewhere, for example by the milvaion-ui image in front of an API that is
    /// not exposed: the API then answers only its own routes, and any other path is a 404.
    /// </summary>
    public bool Enabled { get; set; } = true;
}
