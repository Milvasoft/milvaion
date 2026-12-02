namespace Milvaion.Api.Services.Webhooks;

/// <summary>
/// Settings of the webhook endpoint.
/// </summary>
public class WebhookOptions
{
    /// <summary>
    /// Configuration section.
    /// </summary>
    public const string SectionKey = "MilvaionConfig:Webhooks";

    /// <summary>
    /// Largest request body in bytes.
    /// </summary>
    public int MaxBodyBytes { get; set; } = 256 * 1024;

    /// <summary>
    /// Requests that wait for their run at the same time. Above it a request is answered right away.
    /// </summary>
    public int MaxWaitingRequests { get; set; } = 50;
}
