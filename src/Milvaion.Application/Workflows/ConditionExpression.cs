using System.Text;

namespace Milvaion.Application.Workflows;

/// <summary>
/// Parses and evaluates workflow condition expressions.
/// </summary>
/// <remarks>
/// The grammar is the usual boolean one:
/// <code>
///   expression := term ( '||' term )*
///   term       := factor ( '&amp;&amp;' factor )*
///   factor     := '(' expression ')' | clause
/// </code>
/// <para>
/// This replaces an earlier implementation that split the string on <c>" || "</c> and then on <c>" &amp;&amp; "</c>.
/// That version had two problems worth naming, because both failed silently rather than loudly.
/// </para>
/// <para>
/// It could not express <c>(A || B) &amp;&amp; C</c> at all — there was no way to group, and precedence was fixed
/// at "and binds tighter". And because it matched the separators with their surrounding spaces, an expression
/// written as <c>A&amp;&amp;B</c> was not rejected: it collapsed into one unparseable clause, which evaluated to a
/// constant. A condition that always takes the same branch looks like working software until the day the branch
/// matters.
/// </para>
/// <para>
/// Parentheses are new, so no stored expression contains them. Everything written against the old rules parses
/// identically here, since the precedence is the same.
/// </para>
/// </remarks>
public static class ConditionExpression
{
    private enum TokenType
    {
        Clause,
        And,
        Or,
        OpenParen,
        CloseParen
    }

    private readonly record struct Token(TokenType Type, string Text, int Start);

    /// <summary>
    /// Evaluates <paramref name="expression"/>, deferring each individual clause to <paramref name="evaluateClause"/>.
    /// </summary>
    /// <exception cref="FormatException">The expression is empty or malformed.</exception>
    public static bool Evaluate(string expression, Func<string, bool> evaluateClause)
    {
        var tokens = Tokenize(expression ?? string.Empty);

        if (tokens.Count == 0)
            throw new FormatException("The condition has no expression.");

        var position = 0;
        var result = ParseExpression(tokens, ref position, evaluateClause);

        // Not fully consumed: an unbalanced closing parenthesis, or two clauses without an operator between them.
        if (position != tokens.Count)
            throw new FormatException($"Unexpected '{tokens[position].Text}' in condition expression.");

        return result;
    }

    /// <summary>
    /// The parsed clauses of the expression.
    /// </summary>
    /// <exception cref="FormatException">The expression or one of its clauses is malformed.</exception>
    public static List<ConditionClause> ParseClauses(string expression)
    {
        var clauses = new List<ConditionClause>();

        Evaluate(expression, text =>
        {
            clauses.Add(ConditionClause.Parse(text));
            return true;
        });

        return clauses;
    }

    /// <summary>
    /// Replaces the text of each clause, leaving operators, parentheses and spacing as they are. A malformed
    /// expression is not an error here; it is rejected where the expression is validated.
    /// </summary>
    public static string RewriteClauses(string expression, Func<string, string> rewrite)
    {
        var result = new StringBuilder(expression);

        foreach (var token in Tokenize(expression, strict: false).Where(t => t.Type == TokenType.Clause).Reverse())
            result.Remove(token.Start, token.Text.Length).Insert(token.Start, rewrite(token.Text));

        return result.ToString();
    }

    /// <summary>
    /// Splits the expression into clauses, operators and parentheses.
    /// </summary>
    /// <remarks>
    /// Quote aware, so a parenthesis or an operator inside a compared value - <c>$.label == '(draft)'</c> - stays
    /// part of the clause instead of restructuring the expression around it.
    /// </remarks>
    private static List<Token> Tokenize(string input, bool strict = true)
    {
        var tokens = new List<Token>();
        var buffer = new StringBuilder();
        var quote = '\0';

        // The buffer is always the contiguous input up to "end", so the clause's position follows from its length.
        void FlushClause(int end)
        {
            var raw = buffer.ToString();
            var text = raw.Trim();

            if (text.Length > 0)
                tokens.Add(new Token(TokenType.Clause, text, end - raw.TrimStart().Length));

            buffer.Clear();
        }

        for (var i = 0; i < input.Length; i++)
        {
            var current = input[i];

            if (quote != '\0')
            {
                buffer.Append(current);

                if (current == quote)
                    quote = '\0';

                continue;
            }

            switch (current)
            {
                case '\'':
                case '"':
                    quote = current;
                    buffer.Append(current);
                    continue;

                case '(':
                    FlushClause(i);
                    tokens.Add(new Token(TokenType.OpenParen, "(", i));
                    continue;

                case ')':
                    FlushClause(i);
                    tokens.Add(new Token(TokenType.CloseParen, ")", i));
                    continue;

                case '&' when i + 1 < input.Length && input[i + 1] == '&':
                    FlushClause(i);
                    tokens.Add(new Token(TokenType.And, "&&", i));
                    i++;
                    continue;

                case '|' when i + 1 < input.Length && input[i + 1] == '|':
                    FlushClause(i);
                    tokens.Add(new Token(TokenType.Or, "||", i));
                    i++;
                    continue;

                default:
                    buffer.Append(current);
                    continue;
            }
        }

        if (strict && quote != '\0')
            throw new FormatException("Unterminated quote in condition expression.");

        FlushClause(input.Length);

        return tokens;
    }

    /// <summary>
    /// expression := term ( '||' term )*
    /// </summary>
    /// <remarks>
    /// Both levels evaluate every operand rather than short circuiting. Clause evaluation is a pure lookup
    /// against already loaded occurrences, so there is nothing to save, and evaluating all of them keeps the
    /// result independent of operand order.
    /// </remarks>
    private static bool ParseExpression(List<Token> tokens, ref int position, Func<string, bool> evaluateClause)
    {
        var result = ParseTerm(tokens, ref position, evaluateClause);

        while (position < tokens.Count && tokens[position].Type == TokenType.Or)
        {
            position++;

            result = ParseTerm(tokens, ref position, evaluateClause) || result;
        }

        return result;
    }

    /// <summary>
    /// term := factor ( '&amp;&amp;' factor )*
    /// </summary>
    private static bool ParseTerm(List<Token> tokens, ref int position, Func<string, bool> evaluateClause)
    {
        var result = ParseFactor(tokens, ref position, evaluateClause);

        while (position < tokens.Count && tokens[position].Type == TokenType.And)
        {
            position++;

            result = ParseFactor(tokens, ref position, evaluateClause) && result;
        }

        return result;
    }

    /// <summary>
    /// factor := '(' expression ')' | clause
    /// </summary>
    private static bool ParseFactor(List<Token> tokens, ref int position, Func<string, bool> evaluateClause)
    {
        if (position >= tokens.Count)
            throw new FormatException("Unexpected end of condition expression.");

        var token = tokens[position];

        if (token.Type == TokenType.OpenParen)
        {
            position++;

            var inner = ParseExpression(tokens, ref position, evaluateClause);

            if (position >= tokens.Count || tokens[position].Type != TokenType.CloseParen)
                throw new FormatException("Unbalanced parenthesis in condition expression.");

            position++;

            return inner;
        }

        if (token.Type != TokenType.Clause)
            throw new FormatException($"Expected a clause but found '{token.Text}'.");

        position++;

        return evaluateClause(token.Text);
    }
}
