namespace Milvaion.Application.Utils.Models.Options;

/// <summary>
/// What agent steps may do. Set by whoever runs the server.
/// </summary>
public class AgentOptions
{
    /// <summary>
    /// Configuration section.
    /// </summary>
    public const string SectionKey = "MilvaionConfig:Agents";

    /// <summary>
    /// Addresses of the MCP servers agents may use, compared as a whole. Empty by default: none.
    /// </summary>
    public List<string> AllowedMcpServers { get; set; } = [];

    /// <summary>
    /// Whether an allowed MCP server may have a loopback or private address. Off by default. Link-local addresses are never
    /// contacted.
    /// </summary>
    public bool AllowPrivateMcpAddresses { get; set; }

    /// <summary>
    /// Bytes the answers of an MCP server may have together, per use. Reading stops there.
    /// </summary>
    public long MaxMcpAnswerBytes { get; set; } = 4 * 1024 * 1024;

    /// <summary>
    /// Timeout of a model call.
    /// </summary>
    public int ModelTimeoutSeconds { get; set; } = 300;

    /// <summary>
    /// Timeout of a call to an MCP server.
    /// </summary>
    public int McpTimeoutSeconds { get; set; } = 60;

    /// <summary>
    /// Length of a tool result that is given to the model. The rest is cut off.
    /// </summary>
    public int MaxToolResultLength { get; set; } = 20_000;

    /// <summary>
    /// Tool calls per model call.
    /// </summary>
    public int MaxToolCallsPerTurn { get; set; } = 10;
}
