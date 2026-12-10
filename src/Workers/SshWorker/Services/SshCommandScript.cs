using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Text;
using System.Text.RegularExpressions;

namespace SshWorker.Services;

/// <summary>
/// Builds the text sent to the server for one command: environment variables and working directory first, then the command.
/// </summary>
/// <remarks>
/// SSH servers usually refuse environment variables sent over the protocol (<c>AcceptEnv</c>), so they are exported in
/// POSIX shell syntax in front of the command instead. Values are single-quoted, so they are never expanded or run.
/// </remarks>
public static partial class SshCommandScript
{
    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex VariableName();

    /// <summary>
    /// Returns the command text with the exports and <c>cd</c> in front of it.
    /// </summary>
    /// <exception cref="PermanentJobException">A variable name is not a valid shell name.</exception>
    public static string Build(string command, IReadOnlyDictionary<string, string> environment, string workingDirectory)
    {
        var builder = new StringBuilder();

        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            if (!VariableName().IsMatch(name ?? ""))
                throw new PermanentJobException($"Environment variable name '{name}' is not valid. Use letters, digits and underscores, not starting with a digit.");

            builder.Append("export ").Append(name).Append('=').Append(Quote(value ?? "")).Append("; ");
        }

        if (!string.IsNullOrWhiteSpace(workingDirectory))
            builder.Append("cd ").Append(Quote(workingDirectory)).Append(" && ");

        if (builder.Length == 0)
            return command;

        // A group keeps "a; b" together behind the "cd ... &&"
        return builder.Append("{ ").Append(command).Append("\n}").ToString();
    }

    /// <summary>
    /// Quotes a value for a POSIX shell: <c>it's</c> becomes <c>'it'\''s'</c>.
    /// </summary>
    public static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";
}

/// <summary>
/// Keeps the last characters written to it.
/// </summary>
public sealed class OutputTail(int maxChars)
{
    private readonly StringBuilder _buffer = new();
    private readonly Lock _gate = new();

    /// <summary>
    /// Whether characters were dropped from the start.
    /// </summary>
    public bool Truncated { get; private set; }

    /// <summary>
    /// Adds a line.
    /// </summary>
    public void AppendLine(string line)
    {
        if (maxChars <= 0)
        {
            Truncated |= line.Length > 0;
            return;
        }

        lock (_gate)
        {
            if (_buffer.Length > 0)
                _buffer.Append('\n');

            _buffer.Append(line);

            if (_buffer.Length > maxChars)
            {
                _buffer.Remove(0, _buffer.Length - maxChars);
                Truncated = true;
            }
        }
    }

    /// <inheritdoc/>
    public override string ToString()
    {
        lock (_gate)
            return _buffer.ToString();
    }
}
