using System.Reflection;

namespace Milvaion.Application.Utils;

/// <summary>
/// The version of the running Milvaion API, as written in <c>src/Milvaion.Api/VERSION</c>.
/// </summary>
/// <remarks>
/// The API, Application, Domain and Infrastructure assemblies are stamped from that file by <c>src/Milvaion.Version.props</c>.
/// The informational version is used because it keeps the text of the file (for example <c>2.0.0</c> or <c>2.0.0-rc.1</c>);
/// the build may append <c>+commit</c>, which is cut off.
/// </remarks>
public static class MilvaionVersion
{
    /// <summary>
    /// The version text, for example <c>2.0.0</c>.
    /// </summary>
    public static string Current { get; } = Read(typeof(MilvaionVersion).Assembly);

    /// <summary>
    /// Reads the version of <paramref name="assembly"/> the way <see cref="Current"/> does.
    /// </summary>
    public static string Read(Assembly assembly)
    {
        var informational = assembly?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

        if (!string.IsNullOrWhiteSpace(informational))
            return informational.Split('+')[0];

        return assembly?.GetName().Version?.ToString(3) ?? "0.0.0";
    }
}
