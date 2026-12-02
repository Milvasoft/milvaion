namespace Milvaion.Ai;

/// <summary>
/// The part of an AI job's data that names a connection. At dispatch the API puts the connection's settings next to the
/// name, in the copy that goes to the worker only.
/// </summary>
public class AiJobConnection
{
    /// <summary>
    /// Name of the job in the AI worker. Other jobs are never given connection settings.
    /// </summary>
    public const string JobName = "AiPromptJob";

    /// <summary>
    /// Job data property that names the connection.
    /// </summary>
    public const string NameProperty = "connection";

    /// <summary>
    /// Job data property the settings are put in.
    /// </summary>
    public const string SettingsProperty = "resolvedConnection";

    /// <summary>
    /// Name of the connection.
    /// </summary>
    public string Connection { get; set; }

    /// <summary>
    /// Settings of the connection, or null when the project has no connection with that name.
    /// </summary>
    public AiProviderConfig ResolvedConnection { get; set; }
}
