namespace Milvaion.Application.Workflows.Expressions;

/// <summary>
/// A node of a parsed expression.
/// </summary>
/// <param name="Position">Position in the template.</param>
/// <param name="Depth">Nesting depth. Evaluation recurses, so the parser limits it.</param>
internal abstract record ExpressionNode(int Position, int Depth);

/// <summary>A constant: null, bool, decimal or string.</summary>
internal sealed record LiteralNode(int Position, object Value) : ExpressionNode(Position, 1);

/// <summary><c>input</c>, <c>item</c> or <c>index</c>.</summary>
internal sealed record RootNode(int Position, string Name) : ExpressionNode(Position, 1);

/// <summary><c>steps.key.field</c>, or <c>run.field</c> when there is no key.</summary>
internal sealed record MemberNode(int Position, string StepKey, string Field) : ExpressionNode(Position, 1);

/// <summary>Parentheses. They end a <c>[*]</c> projection: what follows applies to the list, not to each element.</summary>
internal sealed record GroupNode(int Position, ExpressionNode Inner) : ExpressionNode(Position, Inner.Depth + 1);

/// <summary><c>.name</c> or <c>["name"]</c>.</summary>
internal sealed record PropertyNode(int Position, ExpressionNode Target, string Name) : ExpressionNode(Position, Target.Depth + 1);

/// <summary><c>[0]</c> or <c>[-1]</c>.</summary>
internal sealed record IndexNode(int Position, ExpressionNode Target, int Index) : ExpressionNode(Position, Target.Depth + 1);

/// <summary><c>[*]</c>.</summary>
internal sealed record WildcardNode(int Position, ExpressionNode Target) : ExpressionNode(Position, Target.Depth + 1);

/// <summary><c>[?(predicate)]</c>.</summary>
internal sealed record FilterNode(int Position, ExpressionNode Target, ExpressionNode Predicate) : ExpressionNode(Position, Math.Max(Target.Depth, Predicate.Depth) + 1);

/// <summary><c>!x</c> or <c>-x</c>.</summary>
internal sealed record UnaryNode(int Position, string Operator, ExpressionNode Operand) : ExpressionNode(Position, Operand.Depth + 1);

/// <summary>A binary operator.</summary>
internal sealed record BinaryNode(int Position, string Operator, ExpressionNode Left, ExpressionNode Right) : ExpressionNode(Position, Math.Max(Left.Depth, Right.Depth) + 1);

/// <summary><c>condition ? a : b</c>.</summary>
internal sealed record ConditionalNode(int Position, ExpressionNode Condition, ExpressionNode WhenTrue, ExpressionNode WhenFalse)
    : ExpressionNode(Position, Math.Max(Condition.Depth, Math.Max(WhenTrue.Depth, WhenFalse.Depth)) + 1);

/// <summary>A function call.</summary>
internal sealed record CallNode(int Position, string Name, List<ExpressionNode> Arguments)
    : ExpressionNode(Position, Arguments.Select(a => a.Depth).DefaultIfEmpty(0).Max() + 1);
