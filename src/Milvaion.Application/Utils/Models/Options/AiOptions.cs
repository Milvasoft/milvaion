namespace Milvaion.Application.Utils.Models.Options;

/// <summary>
/// How the API reaches AI providers. Set by whoever runs the server.
/// </summary>
public class AiOptions
{
    /// <summary>
    /// Configuration section.
    /// </summary>
    public const string SectionKey = "MilvaionConfig:Ai";

    /// <summary>
    /// Whether AI connections may point at loopback and private addresses, such as an Ollama server next to Milvaion. Off by
    /// default, because project members could otherwise reach services inside the server's network. Link-local addresses
    /// are never contacted. The system proxy is used only while this is on.
    /// </summary>
    public bool AllowPrivateAddresses { get; set; }

    /// <summary>
    /// Bytes an answer of a provider may have. Reading stops there.
    /// </summary>
    public long MaxAnswerBytes { get; set; } = 64 * 1024 * 1024;
}
