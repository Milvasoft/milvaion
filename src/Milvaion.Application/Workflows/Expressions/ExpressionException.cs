namespace Milvaion.Application.Workflows.Expressions;

/// <summary>
/// An expression that cannot be parsed or evaluated.
/// </summary>
/// <param name="message">What is wrong.</param>
/// <param name="position">Zero based position in the template.</param>
public sealed class ExpressionException(string message, int position) : Exception($"{message} (at position {position})")
{
    /// <summary>
    /// Zero based position in the template.
    /// </summary>
    public int Position { get; } = position;
}
