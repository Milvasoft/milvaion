using System.Globalization;
using System.Text;

namespace Milvaion.Application.Workflows.Expressions;

/// <summary>
/// Parses one expression, starting right after its <c>{{</c>.
/// </summary>
/// <remarks>
/// <code>
///   ternary  := coalesce ( '?' ternary ':' ternary )?
///   coalesce := or ( '??' or )*
///   or       := and ( '||' and )*
///   and      := equality ( '&amp;&amp;' equality )*
///   equality := order ( ('=='|'!=') order )*
///   order    := sum ( ('&lt;'|'&lt;='|'&gt;'|'&gt;=') sum )*
///   sum      := product ( ('+'|'-') product )*
///   product  := unary ( ('*'|'/'|'%') unary )*
///   unary    := ('!'|'-') unary | path
///   path     := primary ( '.' name | '[' string ']' | '[' int ']' | '[*]' | '[?(' ternary ')]' )*
///   primary  := literal | '(' ternary ')' | function '(' arguments ')' | root
/// </code>
/// </remarks>
internal sealed class ExpressionParser
{
    /// <summary>
    /// Deepest accepted nesting. Parsing and evaluation recurse, and a deeper expression could overflow the stack.
    /// </summary>
    public const int MaxDepth = 100;

    // Function name -> minimum and maximum number of arguments.
    private static readonly Dictionary<string, (int Min, int Max)> _functions = new(StringComparer.Ordinal)
    {
        ["length"] = (1, 1),
        ["lower"] = (1, 1),
        ["upper"] = (1, 1),
        ["trim"] = (1, 1),
        ["replace"] = (3, 3),
        ["split"] = (2, 2),
        ["join"] = (2, 2),
        ["contains"] = (2, 2),
        ["startsWith"] = (2, 2),
        ["endsWith"] = (2, 2),
        ["substring"] = (2, 3),
        ["first"] = (1, 1),
        ["last"] = (1, 1),
        ["map"] = (2, 2),
        ["filter"] = (2, 2),
        ["sum"] = (1, 1),
        ["min"] = (1, 1),
        ["max"] = (1, 1),
        ["avg"] = (1, 1),
        ["sort"] = (1, 1),
        ["unique"] = (1, 1),
        ["keys"] = (1, 1),
        ["values"] = (1, 1),
        ["toJson"] = (1, 1),
        ["fromJson"] = (1, 1),
        ["toNumber"] = (1, 1),
        ["toString"] = (1, 1),
        ["default"] = (2, 2),
        ["now"] = (0, 0),
        ["formatDate"] = (2, 2),
        ["addSeconds"] = (2, 2),
        ["base64"] = (1, 1),
        ["sha256"] = (1, 1),
        ["uuid"] = (0, 0),
        ["kv"] = (1, 2),
    };

    private static readonly string[] _runFields = ["id", "startedAt"];
    private static readonly string[] _stepFields = ["result", "status", "error"];

    private static readonly string[][] _binaryLevels =
    [
        ["??"],
        ["||"],
        ["&&"],
        ["==", "!="],
        ["<", "<=", ">", ">="],
        ["+", "-"],
        ["*", "/", "%"],
    ];

    // Two character operators first.
    private static readonly string[] _symbols = ["??", "||", "&&", "==", "!=", "<=", ">=", "<", ">", "+", "-", "*", "/", "%", "!", "?", ":", "(", ")", "[", "]", ".", ","];

    private enum TokenType
    {
        Name,
        Number,
        String,
        Symbol,
        End
    }

    private readonly record struct Token(TokenType Type, string Text, int Position);

    private readonly string _template;
    private readonly HashSet<(string Key, string Field)> _stepReferences;
    private readonly List<Token> _tokens = [];
    private int _next;
    private int _depth;

    private ExpressionParser(string template, HashSet<(string Key, string Field)> stepReferences)
    {
        _template = template;
        _stepReferences = stepReferences;
    }

    /// <summary>
    /// Parses the expression whose content starts at <paramref name="start"/>.
    /// </summary>
    /// <param name="template">The whole template.</param>
    /// <param name="start">Position right after the opening braces.</param>
    /// <param name="stepReferences">Receives the steps the expression refers to, with the field it reads.</param>
    /// <param name="end">Position right after the closing braces.</param>
    public static ExpressionNode Parse(string template, int start, HashSet<(string Key, string Field)> stepReferences, out int end)
    {
        var parser = new ExpressionParser(template, stepReferences);

        end = parser.Tokenize(start);

        if (parser.Current.Type == TokenType.End)
            throw new ExpressionException("The expression is empty.", start);

        var node = parser.ParseTernary();

        if (parser.Current.Type != TokenType.End)
            throw parser.Unexpected();

        return node;
    }

    private Token Current => _tokens[_next];

    #region Tokens

    private int Tokenize(int position)
    {
        while (position < _template.Length)
        {
            var current = _template[position];

            if (char.IsWhiteSpace(current))
            {
                position++;
            }
            else if (current == '}' && position + 1 < _template.Length && _template[position + 1] == '}')
            {
                _tokens.Add(new Token(TokenType.End, "}}", position));
                return position + 2;
            }
            else if (current is '\'' or '"')
            {
                position = ReadString(position);
            }
            else if (char.IsAsciiDigit(current))
            {
                position = ReadNumber(position);
            }
            else if (char.IsLetter(current) || current == '_')
            {
                var start = position;

                while (position < _template.Length && (char.IsLetterOrDigit(_template[position]) || _template[position] == '_'))
                    position++;

                _tokens.Add(new Token(TokenType.Name, _template[start..position], start));
            }
            else
            {
                var at = position;
                var symbol = _symbols.FirstOrDefault(s => string.CompareOrdinal(_template, at, s, 0, s.Length) == 0)
                             ?? throw new ExpressionException($"Unexpected '{current}'.", position);

                _tokens.Add(new Token(TokenType.Symbol, symbol, position));
                position += symbol.Length;
            }
        }

        throw new ExpressionException("The expression is not closed with '}}'.", position);
    }

    private int ReadString(int start)
    {
        var quote = _template[start];
        var text = new StringBuilder();
        var position = start + 1;

        while (position < _template.Length)
        {
            var current = _template[position++];

            if (current == quote)
            {
                _tokens.Add(new Token(TokenType.String, text.ToString(), start));
                return position;
            }

            if (current != '\\')
            {
                text.Append(current);
                continue;
            }

            if (position >= _template.Length)
                break;

            var escaped = _template[position++];

            switch (escaped)
            {
                case '\\' or '\'' or '"' or '/':
                    text.Append(escaped);
                    break;
                case 'n':
                    text.Append('\n');
                    break;
                case 'r':
                    text.Append('\r');
                    break;
                case 't':
                    text.Append('\t');
                    break;
                case 'u' when position + 4 <= _template.Length && ushort.TryParse(_template.AsSpan(position, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code):
                    text.Append((char)code);
                    position += 4;
                    break;
                default:
                    throw new ExpressionException($"Unknown escape '\\{escaped}'.", position - 2);
            }
        }

        throw new ExpressionException("The text is not closed.", start);
    }

    private int ReadNumber(int start)
    {
        var position = SkipDigits(start);

        if (CharAt(position) == '.' && char.IsAsciiDigit(CharAt(position + 1)))
            position = SkipDigits(position + 1);

        if (CharAt(position) is 'e' or 'E')
        {
            var exponent = CharAt(position + 1) is '+' or '-' ? position + 2 : position + 1;

            if (char.IsAsciiDigit(CharAt(exponent)))
                position = SkipDigits(exponent);
        }

        _tokens.Add(new Token(TokenType.Number, _template[start..position], start));

        return position;
    }

    private int SkipDigits(int position)
    {
        while (char.IsAsciiDigit(CharAt(position)))
            position++;

        return position;
    }

    private char CharAt(int position) => position < _template.Length ? _template[position] : '\0';

    private bool IsSymbol(string symbol) => Current.Type == TokenType.Symbol && Current.Text == symbol;

    private bool TryTake(string symbol)
    {
        if (!IsSymbol(symbol))
            return false;

        _next++;
        return true;
    }

    private void Expect(string symbol)
    {
        if (!TryTake(symbol))
            throw new ExpressionException($"Expected '{symbol}' but found {Describe(Current)}.", Current.Position);
    }

    private string ExpectName()
    {
        if (Current.Type != TokenType.Name)
            throw new ExpressionException($"Expected a name but found {Describe(Current)}.", Current.Position);

        return _tokens[_next++].Text;
    }

    private ExpressionException Unexpected() => new($"Unexpected {Describe(Current)}.", Current.Position);

    private static string Describe(Token token) => token.Type == TokenType.End ? "the end of the expression" : $"'{token.Text}'";

    #endregion

    #region Grammar

    private ExpressionNode ParseTernary()
    {
        Enter();

        var node = ParseBinary(0);

        if (IsSymbol("?"))
        {
            var position = _tokens[_next++].Position;
            var whenTrue = ParseTernary();

            Expect(":");

            node = Checked(new ConditionalNode(position, node, whenTrue, ParseTernary()));
        }

        _depth--;

        return node;
    }

    private ExpressionNode ParseBinary(int level)
    {
        if (level == _binaryLevels.Length)
            return ParseUnary();

        var left = ParseBinary(level + 1);

        while (Current.Type == TokenType.Symbol && _binaryLevels[level].Contains(Current.Text))
        {
            var op = _tokens[_next++];

            left = Checked(new BinaryNode(op.Position, op.Text, left, ParseBinary(level + 1)));
        }

        return left;
    }

    private ExpressionNode ParseUnary()
    {
        if (!IsSymbol("!") && !IsSymbol("-"))
            return ParsePath();

        Enter();

        var op = _tokens[_next++];
        var node = Checked(new UnaryNode(op.Position, op.Text, ParseUnary()));

        _depth--;

        return node;
    }

    private ExpressionNode ParsePath()
    {
        var node = ParsePrimary();

        while (true)
        {
            var position = Current.Position;

            if (TryTake("."))
                node = new PropertyNode(position, node, ExpectName());
            else if (TryTake("["))
                node = ParseBracket(position, node);
            else
                return node;

            Checked(node);
        }
    }

    private ExpressionNode ParseBracket(int position, ExpressionNode target)
    {
        ExpressionNode node;

        if (Current.Type == TokenType.String)
        {
            node = new PropertyNode(position, target, _tokens[_next++].Text);
        }
        else if (TryTake("*"))
        {
            node = new WildcardNode(position, target);
        }
        else if (TryTake("?"))
        {
            Expect("(");
            node = new FilterNode(position, target, ParseTernary());
            Expect(")");
        }
        else
        {
            var negative = TryTake("-");

            if (Current.Type != TokenType.Number || !int.TryParse(Current.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                throw new ExpressionException("Expected a number, a name in quotes, * or ?(...) between the brackets.", Current.Position);

            _next++;
            node = new IndexNode(position, target, negative ? -index : index);
        }

        Expect("]");

        return node;
    }

    private ExpressionNode ParsePrimary()
    {
        var token = Current;

        if (TryTake("("))
        {
            var inner = ParseTernary();

            Expect(")");

            return Checked(new GroupNode(token.Position, inner));
        }

        switch (token.Type)
        {
            case TokenType.String:
                _next++;
                return new LiteralNode(token.Position, token.Text);

            case TokenType.Number:
                _next++;

                return decimal.TryParse(token.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                    ? new LiteralNode(token.Position, number)
                    : throw new ExpressionException($"The number '{token.Text}' is out of range.", token.Position);

            case TokenType.Name:
                _next++;
                return IsSymbol("(") ? ParseCall(token) : ParseName(token);

            default:
                throw Unexpected();
        }
    }

    private ExpressionNode ParseName(Token name)
    {
        switch (name.Text)
        {
            case "true":
                return new LiteralNode(name.Position, true);
            case "false":
                return new LiteralNode(name.Position, false);
            case "null":
                return new LiteralNode(name.Position, null);
            case "input" or "item" or "index":
                return new RootNode(name.Position, name.Text);
            case "run":
                return new MemberNode(name.Position, null, ParseMember(name, _runFields));
            case "steps":
                var key = ParseMember(name, null);
                var field = ParseMember(name, _stepFields);
                _stepReferences.Add((key, field));
                return new MemberNode(name.Position, key, field);
            default:
                throw new ExpressionException($"Unknown name '{name.Text}'. Expressions start with input, steps, run, item or index.", name.Position);
        }
    }

    private string ParseMember(Token root, string[] allowed)
    {
        string member;
        var position = Current.Position;

        if (TryTake("."))
        {
            member = ExpectName();
        }
        else if (TryTake("[") && Current.Type == TokenType.String)
        {
            member = _tokens[_next++].Text;
            Expect("]");
        }
        else
        {
            throw new ExpressionException(allowed == null ? "'steps' must be followed by a step key." : $"'{root.Text}' must be followed by one of {string.Join(", ", allowed)}.", position);
        }

        if (allowed != null && !allowed.Contains(member))
            throw new ExpressionException($"'{root.Text}' has no '{member}'. Use one of {string.Join(", ", allowed)}.", position);

        return member;
    }

    private CallNode ParseCall(Token name)
    {
        if (!_functions.TryGetValue(name.Text, out var arity))
            throw new ExpressionException($"Unknown function '{name.Text}'.", name.Position);

        Expect("(");

        var arguments = new List<ExpressionNode>();

        if (!IsSymbol(")"))
        {
            do
                arguments.Add(ParseTernary());
            while (TryTake(","));
        }

        Expect(")");

        if (arguments.Count < arity.Min || arguments.Count > arity.Max)
        {
            var expected = arity.Min == arity.Max ? $"{arity.Min}" : $"{arity.Min} to {arity.Max}";

            throw new ExpressionException($"{name.Text} takes {expected} argument(s), not {arguments.Count}.", name.Position);
        }

        // The values are read before the expression is evaluated, so the key must be known without evaluating anything.
        if (name.Text == "kv" && arguments.Exists(a => a is not LiteralNode { Value: string }))
            throw new ExpressionException("kv() takes the key, and optionally the namespace, as quoted text: kv('last-id') or kv('last-id', 'orders').", name.Position);

        return Checked(new CallNode(name.Position, name.Text, arguments));
    }

    private void Enter()
    {
        if (++_depth > MaxDepth)
            throw new ExpressionException("The expression is nested too deeply.", Current.Position);
    }

    private static T Checked<T>(T node) where T : ExpressionNode
        => node.Depth > MaxDepth ? throw new ExpressionException("The expression is nested too deeply.", node.Position) : node;

    #endregion
}
