using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Milvaion.Application.Workflows.Expressions;

/// <summary>
/// Evaluates parsed expressions against one context.
/// </summary>
/// <remarks>
/// Values are null, <see cref="bool"/>, <see cref="decimal"/>, <see cref="string"/>, <see cref="JsonElement"/> (an object,
/// an array, or a number outside the range of decimal) and <c>List&lt;object&gt;</c> (a computed array). JSON from the
/// context is shared, never copied, and all work that grows with the data is charged as evaluation steps.
/// </remarks>
internal sealed class ExpressionEvaluator(JsonElement context, DateTimeOffset now)
{
    // Text and large containers cost a step for every block of this size, so that repeating a cheap call on a big value adds up.
    private const int _charactersPerStep = 4096;
    private const int _membersPerStep = 256;
    private const int _maxResultDepth = 48;
    private const string _isoFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";

    private static readonly string[] _dateFormats = ["yyyy-MM-ddTHH:mm:ss.FFFFFFFK", "yyyy-MM-dd HH:mm:ss.FFFFFFFK", "yyyy-MM-ddTHH:mmK", "yyyy-MM-dd"];
    private static readonly JsonWriterOptions _writerOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly JsonElement _context = context;
    private readonly DateTimeOffset _now = now.ToUniversalTime();

    private int _steps;
    private bool _hasItem;
    private object _item;
    private int _index;

    /// <summary>
    /// Evaluates a node.
    /// </summary>
    /// <exception cref="ExpressionException">The node cannot be evaluated.</exception>
    public object Evaluate(ExpressionNode node) => EvaluateNode(node, out _);

    /// <param name="node">Node to evaluate.</param>
    /// <param name="projected">true when the value is a list whose elements the next path segment applies to.</param>
    private object EvaluateNode(ExpressionNode node, out bool projected)
    {
        Charge(1, node.Position);

        projected = false;

        switch (node)
        {
            case LiteralNode literal:
                return literal.Value;

            case GroupNode group:
                return Evaluate(group.Inner);

            case RootNode root:
                return EvaluateRoot(root);

            case MemberNode member:
                return EvaluateMember(member);

            case PropertyNode property:
                return EvaluateSegment(property.Target,
                                       property.Position,
                                       v => GetProperty(v, property.Name, property.Position),
                                       v => v is JsonElement { ValueKind: JsonValueKind.Object } obj && TryGetProperty(obj, property.Name, property.Position, out _),
                                       out projected);

            case IndexNode index:
                return EvaluateSegment(index.Target,
                                       index.Position,
                                       v => GetIndex(v, index.Index, index.Position),
                                       v => IsArray(v) && ResolveIndex(v, index.Index) >= 0,
                                       out projected);

            case WildcardNode wildcard:
                projected = true;
                return EvaluateWildcard(wildcard);

            case FilterNode filter:
                projected = true;
                return EvaluateFilter(filter);

            case UnaryNode { Operator: "!" } negation:
                return !ToBool(Evaluate(negation.Operand), negation.Position);

            case UnaryNode minus:
                return -ToNumber(Evaluate(minus.Operand), minus.Position);

            case BinaryNode binary:
                return EvaluateBinary(binary);

            case ConditionalNode conditional:
                return Evaluate(ToBool(Evaluate(conditional.Condition), conditional.Position) ? conditional.WhenTrue : conditional.WhenFalse);

            case CallNode call:
                return EvaluateCall(call);

            default:
                throw new ExpressionException("Unknown expression.", node.Position);
        }
    }

    #region Roots and paths

    private object EvaluateRoot(RootNode root)
    {
        if (root.Name == "input")
            return TryGetMember(_context, "input", out var input) ? FromJson(input, root.Position) : null;

        if (_hasItem)
            return root.Name == "item" ? _item : (decimal)_index;

        if (TryGetMember(_context, root.Name, out var value))
            return FromJson(value, root.Position);

        throw new ExpressionException($"'{root.Name}' is only available inside a ForEach, map, filter or [?()].", root.Position);
    }

    private object EvaluateMember(MemberNode member)
    {
        JsonElement owner;

        if (member.StepKey == null)
        {
            if (!TryGetMember(_context, "run", out owner))
                return null;
        }
        else if (!TryGetMember(_context, "steps", out var steps) || !TryGetMember(steps, member.StepKey, out owner))
        {
            throw new ExpressionException($"There is no step '{member.StepKey}' to read from.", member.Position);
        }

        return TryGetMember(owner, member.Field, out var value) ? FromJson(value, member.Position) : null;
    }

    private static bool TryGetMember(JsonElement element, string name, out JsonElement value)
    {
        value = default;

        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value);
    }

    /// <summary>
    /// Applies a path segment to a value, or to each element of a projection. Elements without the segment are left out of
    /// a projection.
    /// </summary>
    private object EvaluateSegment(ExpressionNode target, int position, Func<object, object> read, Func<object, bool> exists, out bool projected)
    {
        var value = EvaluateNode(target, out projected);

        if (!projected)
            return read(value);

        var result = new List<object>();

        foreach (var element in Items(value, position))
        {
            Charge(1, position);

            if (exists(element))
                result.Add(read(element));
        }

        return result;
    }

    private List<object> EvaluateWildcard(WildcardNode node)
    {
        var value = EvaluateNode(node.Target, out var targetProjected);

        if (value == null)
            return [];

        if (!targetProjected)
            return Members(value, node.Position);

        var result = new List<object>();

        foreach (var element in Items(value, node.Position))
        {
            Charge(1, node.Position);

            if (IsArray(element) || element is JsonElement { ValueKind: JsonValueKind.Object })
                result.AddRange(Members(element, node.Position));
        }

        return result;
    }

    private List<object> EvaluateFilter(FilterNode node)
    {
        var value = EvaluateNode(node.Target, out _);

        return value == null ? [] : Filter(Members(value, node.Position), node.Predicate, node.Position);
    }

    private List<object> Filter(List<object> items, ExpressionNode predicate, int position)
    {
        var result = new List<object>();

        ForEach(items, position, item =>
        {
            if (ToBool(Evaluate(predicate), predicate.Position))
                result.Add(item);
        });

        return result;
    }

    private void ForEach(List<object> items, int position, Action<object> action)
    {
        var (hasItem, item, index) = (_hasItem, _item, _index);

        for (var i = 0; i < items.Count; i++)
        {
            Charge(1, position);

            (_hasItem, _item, _index) = (true, items[i], i);
            action(items[i]);
        }

        (_hasItem, _item, _index) = (hasItem, item, index);
    }

    private object GetProperty(object value, string name, int position) => value switch
    {
        null => null,
        JsonElement { ValueKind: JsonValueKind.Object } obj => TryGetProperty(obj, name, position, out var member) ? FromJson(member, position) : null,
        _ => throw new ExpressionException($"Cannot read '{name}' of {TypeName(value)}.", position),
    };

    // Exact name first, then ignoring case: .NET jobs often return PascalCase.
    private bool TryGetProperty(JsonElement obj, string name, int position, out JsonElement value)
    {
        Charge(obj.GetPropertyCount() / _membersPerStep, position);

        if (obj.TryGetProperty(name, out value))
            return true;

        foreach (var property in obj.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        return false;
    }

    private object GetIndex(object value, int index, int position)
    {
        if (value == null)
            return null;

        if (!IsArray(value))
            throw new ExpressionException($"Cannot read [{index}] of {TypeName(value)}.", position);

        Charge(Count(value) / _membersPerStep, position);

        var resolved = ResolveIndex(value, index);

        if (resolved < 0)
            return null;

        return value is List<object> list ? list[resolved] : FromJson(((JsonElement)value)[resolved], position);
    }

    private static int ResolveIndex(object array, int index)
    {
        var count = Count(array);
        var resolved = index < 0 ? count + index : index;

        return resolved >= 0 && resolved < count ? resolved : -1;
    }

    /// <summary>
    /// The elements of an array or the values of an object.
    /// </summary>
    private List<object> Members(object value, int position)
        => value is JsonElement { ValueKind: JsonValueKind.Object } obj ? Properties(obj, position).ConvertAll(p => FromJson(p.Value, position)) : Items(value, position);

    private List<JsonProperty> Properties(JsonElement obj, int position)
    {
        Charge(obj.GetPropertyCount(), position);

        return [.. obj.EnumerateObject()];
    }

    private List<object> Items(object value, int position)
    {
        switch (value)
        {
            case List<object> list:
                return list;

            case JsonElement { ValueKind: JsonValueKind.Array } array:
                Charge(array.GetArrayLength(), position);

                var items = new List<object>(array.GetArrayLength());

                foreach (var element in array.EnumerateArray())
                    items.Add(FromJson(element, position));

                return items;

            default:
                throw new ExpressionException($"Expected an array, not {TypeName(value)}.", position);
        }
    }

    #endregion

    #region Operators

    private object EvaluateBinary(BinaryNode node)
    {
        var position = node.Position;

        switch (node.Operator)
        {
            case "??":
                return Evaluate(node.Left) ?? Evaluate(node.Right);
            case "&&":
                return ToBool(Evaluate(node.Left), position) && ToBool(Evaluate(node.Right), position);
            case "||":
                return ToBool(Evaluate(node.Left), position) || ToBool(Evaluate(node.Right), position);
        }

        var left = Evaluate(node.Left);
        var right = Evaluate(node.Right);

        switch (node.Operator)
        {
            case "==":
                return AreEqual(left, right, position);

            case "!=":
                return !AreEqual(left, right, position);

            case "+" when left is string || right is string:
                return Concat([left, right], position);

            case "<" or "<=" or ">" or ">=":
                // A missing value is neither smaller nor greater than anything.
                if (left == null || right == null)
                    return false;

                var order = Compare(left, right, position);

                return node.Operator switch
                {
                    "<" => order < 0,
                    "<=" => order <= 0,
                    ">" => order > 0,
                    _ => order >= 0,
                };
        }

        var a = ToNumber(left, position);
        var b = ToNumber(right, position);

        if (node.Operator is "/" or "%" && b == 0)
            throw new ExpressionException("Division by zero.", position);

        return Calculate(() => node.Operator switch
        {
            "+" => a + b,
            "-" => a - b,
            "*" => a * b,
            "/" => a / b,
            _ => a % b,
        }, position);
    }

    private static decimal Calculate(Func<decimal> calculation, int position)
    {
        try
        {
            // Dividing by a one with all its decimals drops trailing zeros, so 1.5 * 2 prints as 3 and not as 3.0.
            return calculation() / 1.0000000000000000000000000000m;
        }
        catch (OverflowException)
        {
            throw new ExpressionException("The number is out of range.", position);
        }
    }

    private bool AreEqual(object left, object right, int position)
    {
        Charge(1, position);

        if (left is string a && right is string b)
        {
            ChargeText(Math.Min(a.Length, b.Length), position);
            return string.Equals(a, b, StringComparison.Ordinal);
        }

        if (IsArray(left) && IsArray(right))
        {
            if (Count(left) != Count(right))
                return false;

            var leftItems = Items(left, position);
            var rightItems = Items(right, position);

            for (var i = 0; i < leftItems.Count; i++)
            {
                if (!AreEqual(leftItems[i], rightItems[i], position))
                    return false;
            }

            return true;
        }

        if (left is JsonElement { ValueKind: JsonValueKind.Object } leftObj && right is JsonElement { ValueKind: JsonValueKind.Object } rightObj)
        {
            if (leftObj.GetPropertyCount() != rightObj.GetPropertyCount())
                return false;

            foreach (var property in Properties(leftObj, position))
            {
                Charge(rightObj.GetPropertyCount() / _membersPerStep, position);

                if (!rightObj.TryGetProperty(property.Name, out var other) || !AreEqual(FromJson(property.Value, position), FromJson(other, position), position))
                    return false;
            }

            return true;
        }

        // A number too large or too small for decimal stays a JSON number: compared with another number as a double.
        if (IsLargeNumberPair(left, right))
            return AsDouble(left) == AsDouble(right);

        return left is not JsonElement && right is not JsonElement && Equals(left, right);
    }

    private static bool IsNumber(object value) => value is decimal or JsonElement { ValueKind: JsonValueKind.Number };

    private static bool IsLargeNumberPair(object left, object right)
        => IsNumber(left) && IsNumber(right) && (left is JsonElement || right is JsonElement);

    // Past the range of double too it is infinity, which still compares the right way.
    private static double AsDouble(object number) => number is decimal value
        ? (double)value
        : double.Parse(((JsonElement)number).GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture);

    private int Compare(object left, object right, int position)
    {
        if (left is string a && right is string b)
        {
            ChargeText(Math.Min(a.Length, b.Length), position);
            return string.CompareOrdinal(a, b);
        }

        if (left is decimal x && right is decimal y)
            return x.CompareTo(y);

        if (IsLargeNumberPair(left, right))
            return AsDouble(left).CompareTo(AsDouble(right));

        throw new ExpressionException($"Cannot compare {TypeName(left)} with {TypeName(right)}.", position);
    }

    #endregion

    #region Functions

    private object EvaluateCall(CallNode call)
    {
        var position = call.Position;

        // The second argument of these is evaluated once for each element.
        if (call.Name is "map" or "filter")
        {
            var items = Items(Evaluate(call.Arguments[0]), position);

            if (call.Name == "filter")
                return Filter(items, call.Arguments[1], position);

            var mapped = new List<object>(items.Count);

            ForEach(items, position, _ => mapped.Add(Evaluate(call.Arguments[1])));

            return mapped;
        }

        var args = call.Arguments.ConvertAll(a => Evaluate(a));

        switch (call.Name)
        {
            case "length":
                return Length(args[0], position);
            case "lower":
                return Text(args[0], position).ToLowerInvariant();
            case "upper":
                return Text(args[0], position).ToUpperInvariant();
            case "trim":
                return Text(args[0], position).Trim();
            case "replace":
                return Replace(Text(args[0], position), Text(args[1], position), Text(args[2], position), position);
            case "split":
                return Split(Text(args[0], position), Text(args[1], position), position);
            case "join":
                return Join(Items(args[0], position), Text(args[1], position), position);
            case "contains":
                return IsArray(args[0])
                    ? Items(args[0], position).Any(i => AreEqual(i, args[1], position))
                    : Text(args[0], position).Contains(Text(args[1], position), StringComparison.Ordinal);
            case "startsWith":
                return Text(args[0], position).StartsWith(Text(args[1], position), StringComparison.Ordinal);
            case "endsWith":
                return Text(args[0], position).EndsWith(Text(args[1], position), StringComparison.Ordinal);
            case "substring":
                return Substring(Text(args[0], position), args, position);
            case "first":
                return GetIndex(args[0], 0, position);
            case "last":
                return GetIndex(args[0], -1, position);
            case "sum":
                return Sum(Items(args[0], position), position);
            case "avg":
                return Average(Items(args[0], position), position);
            case "min":
                return Extreme(Items(args[0], position), -1, position);
            case "max":
                return Extreme(Items(args[0], position), 1, position);
            case "sort":
                return Sort(Items(args[0], position), position);
            case "unique":
                return Unique(Items(args[0], position), position);
            case "keys":
                return Properties(Object(args[0], position), position).ConvertAll<object>(p => p.Name);
            case "values":
                return Members(Object(args[0], position), position);
            case "toJson":
                return Serialize(args[0], position);
            case "fromJson":
                return ParseJson(Text(args[0], position), position);
            case "toNumber":
                return ParseNumber(args[0], position);
            case "toString":
                return ToText(args[0], position);
            case "default":
                return (args[0] is null or "") ? args[1] : args[0];
            case "now":
                return _now.ToString(_isoFormat, CultureInfo.InvariantCulture);
            case "formatDate":
                return FormatDate(ParseDate(args[0], position), Text(args[1], position), position);
            case "addSeconds":
                return AddSeconds(ParseDate(args[0], position), ToNumber(args[1], position), position);
            case "base64":
                return CheckedText(Convert.ToBase64String(Encoding.UTF8.GetBytes(Text(args[0], position))), position);
            case "sha256":
                return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Text(args[0], position))));
            case "uuid":
                return Guid.NewGuid().ToString();
            case "kv":
                return TryGetMember(_context, "kv", out var kv) && TryGetMember(kv, KvExpressions.Name(args.Count > 1 ? (string)args[1] : null, (string)args[0]), out var stored)
                    ? FromJson(stored, position)
                    : null;
            default:
                throw new ExpressionException($"Unknown function '{call.Name}'.", position);
        }
    }

    private static decimal Length(object value, int position) => value switch
    {
        null => 0,
        string text => text.Length,
        JsonElement { ValueKind: JsonValueKind.Object } obj => obj.GetPropertyCount(),
        _ => IsArray(value) ? Count(value) : throw new ExpressionException($"Expected text, an array or an object, not {TypeName(value)}.", position),
    };

    private string Replace(string text, string oldValue, string newValue, int position)
    {
        if (oldValue.Length == 0)
            throw new ExpressionException("replace needs a text to look for.", position);

        long count = 0;

        for (var i = text.IndexOf(oldValue, StringComparison.Ordinal); i >= 0; i = text.IndexOf(oldValue, i + oldValue.Length, StringComparison.Ordinal))
            count++;

        // Before building it: the result can be far larger than the arguments.
        CheckSize(text.Length + (count * (newValue.Length - oldValue.Length)), position);

        return CheckedText(text.Replace(oldValue, newValue, StringComparison.Ordinal), position);
    }

    private List<object> Split(string text, string separator, int position)
    {
        if (separator.Length == 0)
            throw new ExpressionException("split needs a separator.", position);

        var parts = text.Split(separator);

        Charge(parts.Length, position);

        return [.. parts];
    }

    private string Join(List<object> items, string separator, int position)
    {
        var parts = new List<object>();

        foreach (var item in items)
        {
            Charge(1, position);

            if (parts.Count > 0)
                parts.Add(separator);

            parts.Add(item);
        }

        return Concat(parts, position);
    }

    private static string Substring(string text, List<object> args, int position)
    {
        var start = (int)Math.Clamp(Math.Truncate(ToNumber(args[1], position)), 0, text.Length);
        var length = args.Count > 2 ? (int)Math.Clamp(Math.Truncate(ToNumber(args[2], position)), 0, text.Length - start) : text.Length - start;

        return text.Substring(start, length);
    }

    private decimal Sum(List<object> items, int position)
    {
        Charge(items.Count, position);

        return Calculate(() => items.Sum(i => ToNumber(i, position)), position);
    }

    private object Average(List<object> items, int position)
    {
        Charge(items.Count, position);

        return items.Count == 0 ? null : Calculate(() => items.Sum(i => ToNumber(i, position)) / items.Count, position);
    }

    private object Extreme(List<object> items, int sign, int position)
    {
        object result = null;

        foreach (var item in items)
        {
            Charge(1, position);

            // The first element is compared with itself, so a value that cannot be compared is always an error.
            if (Compare(item, result ?? item, position) * sign > 0 || result == null)
                result = item;
        }

        return result;
    }

    private List<object> Sort(List<object> items, int position)
    {
        Charge(items.Count, position);

        if (items.Any(i => i is not (string or decimal) || i.GetType() != items[0].GetType()))
            throw new ExpressionException("sort needs an array of numbers or an array of texts.", position);

        return [.. items.OrderBy(i => i, Comparer<object>.Create(static (a, b) => a is decimal number ? number.CompareTo((decimal)b) : string.CompareOrdinal((string)a, (string)b)))];
    }

    private List<object> Unique(List<object> items, int position)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<object>();

        foreach (var item in items)
        {
            Charge(1, position);

            // Compared by its JSON, with numbers in one form: 1 and 1.0 are the same.
            if (seen.Add(Serialize(item is decimal number ? Calculate(() => number, position) : item, position)))
                result.Add(item);
        }

        return result;
    }

    private object ParseJson(string text, int position)
    {
        try
        {
            using var document = JsonDocument.Parse(text);

            return FromJson(document.RootElement.Clone(), position);
        }
        catch (JsonException)
        {
            throw new ExpressionException("fromJson got text that is not JSON.", position);
        }
    }

    private static decimal ParseNumber(object value, int position)
    {
        if (value is not string text)
            return ToNumber(value, position);

        return decimal.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number
            : throw new ExpressionException("The text is not a number.", position);
    }

    /// <summary>
    /// Whether a text is a date the date functions accept.
    /// </summary>
    public static bool IsDate(string text) => TryParseDate(text, out _);

    /// <summary>
    /// Reads an ISO 8601 date. One without an offset is in UTC.
    /// </summary>
    /// <exception cref="ExpressionException">It is not a date.</exception>
    public static DateTimeOffset ParseDate(object value, int position)
        => value is string text && TryParseDate(text, out var date) ? date : throw new ExpressionException("Expected an ISO 8601 date.", position);

    private static bool TryParseDate(string text, out DateTimeOffset date)
        => DateTimeOffset.TryParseExact(text, _dateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out date);

    private string FormatDate(DateTimeOffset date, string format, int position)
    {
        try
        {
            return CheckedText(date.ToString(format, CultureInfo.InvariantCulture), position);
        }
        catch (FormatException)
        {
            throw new ExpressionException("The date format is not valid.", position);
        }
    }

    private static string AddSeconds(DateTimeOffset date, decimal seconds, int position)
    {
        try
        {
            return date.AddSeconds((double)seconds).ToString(_isoFormat, CultureInfo.InvariantCulture);
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new ExpressionException("The date is out of range.", position);
        }
    }

    #endregion

    #region Values

    /// <summary>
    /// The texts of the values, one after the other.
    /// </summary>
    public string Concat(IEnumerable<object> values, int position)
    {
        var text = new StringBuilder();

        foreach (var value in values)
        {
            text.Append(ToText(value, position));
            CheckSize(text.Length, position);
        }

        return CheckedText(text.ToString(), position);
    }

    /// <summary>
    /// The value as JSON.
    /// </summary>
    public string Serialize(object value, int position)
    {
        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(buffer, _writerOptions))
            Write(writer, value, 0, position);

        ChargeText(buffer.WrittenCount, position);

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>
    /// Checks and charges a text that was built here.
    /// </summary>
    public string CheckedText(string text, int position)
    {
        CheckSize(Encoding.UTF8.GetByteCount(text), position);
        ChargeText(text.Length, position);

        return WellFormed(text);
    }

    private string ToText(object value, int position) => value switch
    {
        null => string.Empty,
        string text => text,
        bool flag => flag ? "true" : "false",
        decimal number => number.ToString(CultureInfo.InvariantCulture),
        _ => Serialize(value, position),
    };

    private static void Write(Utf8JsonWriter writer, object value, int depth, int position)
    {
        if (depth > _maxResultDepth)
            throw new ExpressionException("The value is nested too deeply.", position);

        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;

            case bool flag:
                writer.WriteBooleanValue(flag);
                break;

            case decimal number:
                writer.WriteNumberValue(number);
                break;

            case string text:
                writer.WriteStringValue(WellFormed(text));
                break;

            case List<object> list:
                writer.WriteStartArray();

                foreach (var item in list)
                    Write(writer, item, depth + 1, position);

                writer.WriteEndArray();
                break;

            case JsonElement { ValueKind: JsonValueKind.Array } array:
                writer.WriteStartArray();

                foreach (var item in array.EnumerateArray())
                    Write(writer, item, depth + 1, position);

                writer.WriteEndArray();
                break;

            case JsonElement { ValueKind: JsonValueKind.Object } obj:
                writer.WriteStartObject();

                foreach (var property in obj.EnumerateObject())
                {
                    writer.WritePropertyName(property.Name);
                    Write(writer, property.Value, depth + 1, position);
                }

                writer.WriteEndObject();
                break;

            case JsonElement element:
                element.WriteTo(writer);
                break;
        }

        CheckSize(writer.BytesCommitted + writer.BytesPending, position);
    }

    // Half of a surrogate pair (from substring or an escape) cannot be written as UTF-8.
    private static string WellFormed(string text) => text.Any(char.IsSurrogate) ? Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text)) : text;

    private object FromJson(JsonElement element, int position)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                var text = element.GetString();
                ChargeText(text.Length, position);
                return text;

            case JsonValueKind.Number:
                return element.TryGetDecimal(out var number) ? number : element;

            case JsonValueKind.True:
                return true;

            case JsonValueKind.False:
                return false;

            case JsonValueKind.Object or JsonValueKind.Array:
                return element;

            default:
                return null;
        }
    }

    private string Text(object value, int position)
    {
        if (value is not string text)
            throw new ExpressionException($"Expected text, not {TypeName(value)}.", position);

        ChargeText(text.Length, position);

        return text;
    }

    private static JsonElement Object(object value, int position)
        => value is JsonElement { ValueKind: JsonValueKind.Object } obj ? obj : throw new ExpressionException($"Expected an object, not {TypeName(value)}.", position);

    private static decimal ToNumber(object value, int position) => value switch
    {
        decimal number => number,
        JsonElement { ValueKind: JsonValueKind.Number } => throw new ExpressionException("The number is out of range.", position),
        _ => throw new ExpressionException($"Expected a number, not {TypeName(value)}.", position),
    };

    private static bool ToBool(object value, int position) => value switch
    {
        null => false,
        bool flag => flag,
        _ => throw new ExpressionException($"Expected true or false, not {TypeName(value)}.", position),
    };

    private static bool IsArray(object value) => value is List<object> or JsonElement { ValueKind: JsonValueKind.Array };

    private static int Count(object array) => array is List<object> list ? list.Count : ((JsonElement)array).GetArrayLength();

    private static string TypeName(object value) => value switch
    {
        null => "null",
        string => "text",
        bool => "true or false",
        decimal or JsonElement { ValueKind: JsonValueKind.Number } => "a number",
        JsonElement { ValueKind: JsonValueKind.Object } => "an object",
        _ => "an array",
    };

    #endregion

    #region Limits

    private void Charge(int steps, int position)
    {
        _steps += steps;

        if (_steps > ExpressionTemplate.MaxSteps)
            throw new ExpressionException($"The evaluation takes more than {ExpressionTemplate.MaxSteps} steps.", position);
    }

    private void ChargeText(int length, int position) => Charge(length / _charactersPerStep, position);

    private static void CheckSize(long size, int position)
    {
        if (size > ExpressionTemplate.MaxResultBytes)
            throw new ExpressionException("The result is larger than 1 MB.", position);
    }

    #endregion
}
