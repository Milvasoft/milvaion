using Milvaion.Application.KeyValue;

namespace Milvaion.Application.Workflows.Expressions;

/// <summary>
/// The <c>kv('key')</c> and <c>kv('key', 'namespace')</c> expression function: reads a value of the project's key/value
/// store. Expressions are evaluated without I/O, so the values a template reads are loaded before, by the keys written
/// in it (<see cref="Keys"/>), and handed to the evaluation through <see cref="Use"/>.
/// </summary>
public static class KvExpressions
{
    private static readonly AsyncLocal<Func<string, string, string>> _current = new();

    /// <summary>
    /// How a key is named in the evaluation context: <c>namespace/key</c>.
    /// </summary>
    public static string Name(string ns, string key)
    {
        var space = string.IsNullOrWhiteSpace(ns) ? KvRules.DefaultNamespace : ns.Trim().ToLowerInvariant();

        return $"{space}/{key?.Trim()}";
    }

    /// <summary>
    /// The values that expressions evaluated in this async flow read, until the returned value is disposed. The lookup gets
    /// the namespace and the key and returns the value as JSON, or null when there is none.
    /// </summary>
    public static IDisposable Use(Func<string, string, string> lookup)
    {
        var previous = _current.Value;

        _current.Value = lookup;

        return new Restore(previous);
    }

    /// <summary>
    /// The lookup in use; null outside <see cref="Use"/>.
    /// </summary>
    public static Func<string, string, string> Current => _current.Value;

    /// <summary>
    /// The keys a template reads with <c>kv()</c>: namespace and key.
    /// </summary>
    public static IReadOnlyCollection<(string Namespace, string Key)> Keys(ExpressionTemplate template)
    {
        var keys = new HashSet<(string, string)>();

        foreach (var node in template.Nodes)
            Collect(node, keys);

        return keys;
    }

    private static void Collect(ExpressionNode node, HashSet<(string, string)> keys)
    {
        switch (node)
        {
            case CallNode call:
                if (call.Name == "kv" && call.Arguments is [LiteralNode { Value: string key }, ..])
                {
                    var ns = call.Arguments.Count > 1 && call.Arguments[1] is LiteralNode { Value: string space } ? space : null;

                    keys.Add((string.IsNullOrWhiteSpace(ns) ? KvRules.DefaultNamespace : ns.Trim().ToLowerInvariant(), key.Trim()));
                }

                foreach (var argument in call.Arguments)
                    Collect(argument, keys);

                break;
            case GroupNode group:
                Collect(group.Inner, keys);
                break;
            case PropertyNode property:
                Collect(property.Target, keys);
                break;
            case IndexNode index:
                Collect(index.Target, keys);
                break;
            case WildcardNode wildcard:
                Collect(wildcard.Target, keys);
                break;
            case FilterNode filter:
                Collect(filter.Target, keys);
                Collect(filter.Predicate, keys);
                break;
            case UnaryNode unary:
                Collect(unary.Operand, keys);
                break;
            case BinaryNode binary:
                Collect(binary.Left, keys);
                Collect(binary.Right, keys);
                break;
            case ConditionalNode conditional:
                Collect(conditional.Condition, keys);
                Collect(conditional.WhenTrue, keys);
                Collect(conditional.WhenFalse, keys);
                break;
        }
    }

    private sealed class Restore(Func<string, string, string> previous) : IDisposable
    {
        public void Dispose() => _current.Value = previous;
    }
}
