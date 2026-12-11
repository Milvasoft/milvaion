using AngleSharp;
using AngleSharp.Dom;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HttpWorker.Scraping;

/// <summary>
/// Reads values out of an HTML page with CSS selectors. No network: it works on a parsed document.
/// </summary>
public static partial class HtmlExtractor
{
    private static readonly TimeSpan _regexTimeout = TimeSpan.FromSeconds(2);

    // Pages still come in windows-1254, iso-8859-9, shift_jis and gb2312; .NET knows only the Unicode ones without this.
    static HtmlExtractor() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    // Attributes that hold a URL; their values are made absolute.
    private static readonly HashSet<string> _urlAttributes = new(StringComparer.OrdinalIgnoreCase) { "href", "src", "action", "data-src", "data-href", "poster", "srcset", "data-original" };

    /// <summary>
    /// Parses HTML as it would be served from <paramref name="url"/>, so relative links resolve against it.
    /// </summary>
    public static async Task<IDocument> ParseAsync(string html, string url, CancellationToken cancellationToken = default)
    {
        var context = BrowsingContext.New(Configuration.Default);

        return await context.OpenAsync(response => response.Content(html ?? "").Address(url), cancellationToken);
    }

    /// <summary>
    /// Parses an HTTP response body; the charset is taken from the content type or the page itself.
    /// </summary>
    public static async Task<IDocument> ParseAsync(Stream body, string url, string contentType, CancellationToken cancellationToken = default)
    {
        var context = BrowsingContext.New(Configuration.Default);

        return await context.OpenAsync(response =>
        {
            response.Content(body).Address(url);

            if (!string.IsNullOrEmpty(contentType))
                response.Header("Content-Type", contentType);
        }, cancellationToken);
    }

    /// <summary>
    /// The fields, read from the document.
    /// </summary>
    public static JsonObject ReadFields(IParentNode root, IDictionary<string, ScrapeField> fields, Uri baseUri)
    {
        var result = new JsonObject();

        foreach (var (name, field) in fields ?? new Dictionary<string, ScrapeField>())
            result[name] = Read(root, field, baseUri);

        return result;
    }

    /// <summary>
    /// The items of the document, each an object of its fields.
    /// </summary>
    public static List<JsonObject> ReadItems(IParentNode root, ScrapeItems items, Uri baseUri)
    {
        var list = new List<JsonObject>();

        if (items == null || string.IsNullOrWhiteSpace(items.Selector))
            return list;

        foreach (var element in Select(root, items.Selector))
        {
            // An item with no fields is its text, so a selector alone gives a list of something.
            var item = items.Fields?.Count > 0 ? ReadFields(element, items.Fields, baseUri) : new JsonObject { ["text"] = Clean(element.TextContent) };

            list.Add(item);
        }

        return list;
    }

    /// <summary>
    /// The value of one field: the first match, a list when <see cref="ScrapeField.All"/>, null when nothing matches.
    /// </summary>
    public static JsonNode Read(IParentNode root, ScrapeField field, Uri baseUri)
    {
        var matches = Select(root, field.Selector).ToList();

        if (field.Type == ScrapeValueType.Exists)
            return JsonValue.Create(matches.Count > 0);

        if (field.All)
        {
            var array = new JsonArray();

            foreach (var match in matches)
            {
                var value = Convert(ValueOf(match, field, baseUri), field);

                if (value != null)
                    array.Add(value);
            }

            return array;
        }

        foreach (var match in matches)
        {
            // The first match that yields something: a regex may skip elements that do not hold the value.
            var value = Convert(ValueOf(match, field, baseUri), field);

            if (value != null)
                return value;
        }

        return null;
    }

    /// <summary>
    /// The page's title, description, canonical URL, Open Graph and Twitter tags, and its JSON-LD blocks.
    /// </summary>
    public static JsonObject ReadMetadata(IDocument document, Uri baseUri)
    {
        string Meta(string name) => document.QuerySelector($"meta[name='{name}' i], meta[property='{name}' i]")?.GetAttribute("content")?.Trim();

        var openGraph = new JsonObject();

        foreach (var meta in document.QuerySelectorAll("meta[property^='og:'], meta[name^='twitter:']"))
        {
            var key = meta.GetAttribute("property") ?? meta.GetAttribute("name");
            var content = meta.GetAttribute("content");

            if (!string.IsNullOrEmpty(key) && content != null && !openGraph.ContainsKey(key))
                openGraph[key] = content.Trim();
        }

        var jsonLd = new JsonArray();

        foreach (var script in document.QuerySelectorAll("script[type='application/ld+json']"))
        {
            try
            {
                if (JsonNode.Parse(script.TextContent) is { } node)
                    jsonLd.Add(node);
            }
            catch (JsonException)
            {
                // Pages often ship broken JSON-LD; it is left out rather than failing the scrape.
            }
        }

        return new JsonObject
        {
            ["title"] = Clean(document.Title),
            ["description"] = Meta("description"),
            ["canonical"] = Absolute(document.QuerySelector("link[rel='canonical']")?.GetAttribute("href"), baseUri),
            ["language"] = document.DocumentElement?.GetAttribute("lang"),
            ["openGraph"] = openGraph,
            ["jsonLd"] = jsonLd,
        };
    }

    /// <summary>
    /// The readable text of the page: scripts, styles and hidden template parts left out, whitespace collapsed per block.
    /// </summary>
    public static string ReadableText(IDocument document)
    {
        var body = document.Body?.Clone(true) as IElement;

        if (body == null)
            return "";

        foreach (var element in body.QuerySelectorAll("script, style, noscript, template, svg, iframe").ToList())
            element.Remove();

        var text = new StringBuilder();

        foreach (var line in body.TextContent.Split('\n'))
        {
            var clean = Clean(line);

            if (clean.Length > 0)
                text.AppendLine(clean);
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>
    /// The absolute URL of the next page, or null.
    /// </summary>
    public static string NextPage(IDocument document, string selector, Uri baseUri)
    {
        var link = Select(document, selector).FirstOrDefault();
        var href = link?.GetAttribute("href");

        return string.IsNullOrWhiteSpace(href) || href.StartsWith('#') || href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ? null : Absolute(href, baseUri);
    }

    /// <summary>
    /// Whether a value counts as missing for a required field.
    /// </summary>
    public static bool IsEmpty(JsonNode value) => value switch
    {
        null => true,
        JsonArray array => array.Count == 0,
        JsonValue v when v.GetValueKind() == JsonValueKind.String => string.IsNullOrWhiteSpace(v.GetValue<string>()),
        JsonValue v when v.GetValueKind() == JsonValueKind.False => true,
        _ => false,
    };

    /// <summary>
    /// A number as written on web pages: "₺1.234,56", "$1,234.56", "1 234,5", "%20".
    /// </summary>
    public static decimal? ParseNumber(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var match = NumberPattern().Match(text);

        if (!match.Success)
            return null;

        var raw = match.Value.Replace(" ", "").Replace(" ", "").Replace(" ", "").Replace("'", "");
        var negative = raw.StartsWith('-');

        raw = raw.TrimStart('-', '+');

        var lastDot = raw.LastIndexOf('.');
        var lastComma = raw.LastIndexOf(',');

        if (lastDot >= 0 && lastComma >= 0)
        {
            // Both present: the later one is the decimal separator.
            var decimalSeparator = lastDot > lastComma ? '.' : ',';
            var thousands = decimalSeparator == '.' ? "," : ".";

            raw = raw.Replace(thousands, "").Replace(decimalSeparator, '.');
        }
        else if (lastComma >= 0 || lastDot >= 0)
        {
            var separator = lastComma >= 0 ? ',' : '.';
            var parts = raw.Split(separator);

            // One separator followed by exactly three digits, used more than once or after a short head, is a
            // thousands separator ("1.234", "12,345,678"); otherwise a decimal one ("12,5", "0.75").
            var thousandsOnly = parts.Length > 2 || (parts.Length == 2 && parts[1].Length == 3 && parts[0].Length is > 0 and <= 3 && parts[0] != "0");

            raw = thousandsOnly ? raw.Replace(separator.ToString(), "") : raw.Replace(separator, '.');
        }

        return decimal.TryParse(raw, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) ? (negative ? -number : number) : null;
    }

    private static IEnumerable<IElement> Select(IParentNode root, string selector)
    {
        if (string.IsNullOrWhiteSpace(selector) || selector.Trim() == ".")
            return root is IElement self ? [self] : root is IDocument document && document.DocumentElement != null ? [document.DocumentElement] : [];

        try
        {
            return root.QuerySelectorAll(selector.Trim());
        }
        catch (Exception ex) when (ex is DomException or ArgumentException)
        {
            throw new FormatException($"'{selector}' is not a valid CSS selector.", ex);
        }
    }

    private static string ValueOf(IElement element, ScrapeField field, Uri baseUri)
    {
        var attribute = field.Attribute?.Trim();

        if (field.Type == ScrapeValueType.Html && string.IsNullOrEmpty(attribute))
            return element.InnerHtml;

        if (string.IsNullOrEmpty(attribute) || attribute.Equals("text", StringComparison.OrdinalIgnoreCase))
        {
            // A form control shows its value, not its text.
            if (element.LocalName is "input" or "select" or "textarea" && element.GetAttribute("value") is { } formValue)
                return formValue;

            return Clean(element.TextContent);
        }

        if (attribute.Equals("html", StringComparison.OrdinalIgnoreCase))
            return element.InnerHtml;

        if (attribute.Equals("outerHtml", StringComparison.OrdinalIgnoreCase))
            return element.OuterHtml;

        var value = element.GetAttribute(attribute);

        if (value == null)
            return null;

        if (attribute.Equals("srcset", StringComparison.OrdinalIgnoreCase))
            value = value.Split(',').Select(s => s.Trim().Split(' ')[0]).LastOrDefault(s => s.Length > 0);

        return _urlAttributes.Contains(attribute) || field.Type == ScrapeValueType.Url ? Absolute(value, baseUri) : value.Trim();
    }

    private static JsonNode Convert(string value, ScrapeField field)
    {
        if (value == null)
            return null;

        if (!string.IsNullOrEmpty(field.Regex))
        {
            Match match;

            try
            {
                match = new Regex(field.Regex, RegexOptions.CultureInvariant, _regexTimeout).Match(value);
            }
            catch (ArgumentException ex)
            {
                throw new FormatException($"'{field.Regex}' is not a valid regular expression: {ex.Message}", ex);
            }

            if (!match.Success)
                return null;

            value = match.Groups.Count > 1 && match.Groups[1].Success ? match.Groups[1].Value : match.Value;
        }

        return field.Type switch
        {
            ScrapeValueType.Number => ParseNumber(value) is { } number ? JsonValue.Create(number) : null,
            ScrapeValueType.Html => JsonValue.Create(value),
            _ => string.IsNullOrEmpty(value) ? null : JsonValue.Create(value.Trim()),
        };
    }

    private static string Absolute(string href, Uri baseUri)
    {
        if (string.IsNullOrWhiteSpace(href))
            return null;

        href = href.Trim();

        return baseUri != null && Uri.TryCreate(baseUri, href, out var absolute) ? absolute.ToString() : href;
    }

    private static string Clean(string text) => string.IsNullOrEmpty(text) ? "" : Whitespace().Replace(text, " ").Trim();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"[-+]?\d[\d\s  .,']*")]
    private static partial Regex NumberPattern();
}
