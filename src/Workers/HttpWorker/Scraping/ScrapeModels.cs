using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HttpWorker.Scraping;

/// <summary>
/// How a page is loaded.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ScrapeRenderMode
{
    /// <summary>A plain HTTP request; when a required field or the item list comes back empty and a browser is configured, the page is loaded again in the browser.</summary>
    Auto,

    /// <summary>A plain HTTP request only. Fast; sees what the server sends, not what JavaScript adds later.</summary>
    Http,

    /// <summary>A headless browser runs the page's JavaScript first. Needs HttpWorker:Browser:Endpoint.</summary>
    Browser
}

/// <summary>
/// What a value is converted to.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ScrapeValueType
{
    /// <summary>Text, whitespace collapsed.</summary>
    String,

    /// <summary>A number: currency signs and thousands separators are dropped, "1.234,56" and "1,234.56" both read as 1234.56.</summary>
    Number,

    /// <summary>An absolute URL, resolved against the page.</summary>
    Url,

    /// <summary>True when the selector matches anything.</summary>
    Exists,

    /// <summary>The value as HTML.</summary>
    Html
}

/// <summary>
/// One value to read from a page or from an item. In JSON it may also be written as a string: <c>"h1"</c> (the
/// text), <c>"a.next @href"</c> (an attribute) or <c>"img @src"</c>.
/// </summary>
[JsonConverter(typeof(ScrapeFieldConverter))]
public class ScrapeField
{
    /// <summary>
    /// CSS selector. Empty or "." is the element itself (useful inside items).
    /// </summary>
    [Description("CSS selector, e.g. h1, .price, a.next. Empty or '.' is the item element itself.")]
    public string Selector { get; set; }

    /// <summary>
    /// What to read: text (default), html, outerHtml, or an attribute name such as href, src, content, data-id.
    /// </summary>
    [Description("text (default), html, outerHtml, or an attribute name such as href, src, content, data-id")]
    public string Attribute { get; set; }

    /// <summary>
    /// Every match as a list instead of the first one.
    /// </summary>
    [Description("Return every match as a list instead of the first")]
    public bool All { get; set; }

    /// <summary>
    /// Conversion of the value.
    /// </summary>
    [DefaultValue(ScrapeValueType.String)]
    [Description("String, Number, Url, Exists or Html")]
    public ScrapeValueType Type { get; set; } = ScrapeValueType.String;

    /// <summary>
    /// A regular expression applied to the text; the first group is kept when there is one, else the whole match.
    /// </summary>
    [Description("Regular expression on the value; keeps group 1 when present, else the whole match")]
    public string Regex { get; set; }
}

/// <summary>
/// A repeating element of a page, such as a product card or a table row, read into a list of objects.
/// </summary>
public class ScrapeItems
{
    /// <summary>
    /// The selector of each item.
    /// </summary>
    [Required]
    [Description("CSS selector of each repeating element, e.g. .product or table tr")]
    public string Selector { get; set; }

    /// <summary>
    /// The fields of an item, read inside it.
    /// </summary>
    [Description("Fields read inside each item: name -> selector, e.g. { \"name\": \"h2\", \"url\": \"a @href\" }")]
    public Dictionary<string, ScrapeField> Fields { get; set; } = [];

    /// <summary>
    /// At most this many items in total; 0 for no limit.
    /// </summary>
    [DefaultValue(0)]
    [Description("Stop after this many items in total; 0 for no limit")]
    public int Limit { get; set; }
}

/// <summary>
/// Following "next page" links.
/// </summary>
public class ScrapePagination
{
    /// <summary>
    /// The link to the next page; its href is followed.
    /// </summary>
    [Required]
    [Description("CSS selector of the next-page link, e.g. a[rel=next] or .pagination .next")]
    public string NextSelector { get; set; }

    /// <summary>
    /// Pages to read in all, the first one included.
    /// </summary>
    [DefaultValue(5)]
    [Description("Pages to read in all, the first one included (max 100)")]
    public int MaxPages { get; set; } = 5;

    /// <summary>
    /// Wait between pages, to stay polite.
    /// </summary>
    [DefaultValue(1000)]
    [Description("Milliseconds to wait between pages")]
    public int DelayMs { get; set; } = 1000;
}

/// <summary>
/// Browser options; used when the page is rendered in the browser.
/// </summary>
public class ScrapeBrowserOptions
{
    /// <summary>
    /// Wait until this selector appears before reading the page.
    /// </summary>
    [Description("Wait until this CSS selector exists before reading the page")]
    public string WaitForSelector { get; set; }

    /// <summary>
    /// Extra wait after the page has loaded.
    /// </summary>
    [DefaultValue(0)]
    [Description("Extra milliseconds to wait after the page loads")]
    public int WaitMs { get; set; }

    /// <summary>
    /// Scroll to the bottom this many times, for pages that load more as they scroll.
    /// </summary>
    [DefaultValue(0)]
    [Description("Scroll to the bottom this many times (infinite-scroll pages)")]
    public int Scrolls { get; set; }

    /// <summary>
    /// Load images, fonts and media too. Off: faster, and the text is the same.
    /// </summary>
    [DefaultValue(false)]
    [Description("Also load images, fonts and media (slower)")]
    public bool LoadMedia { get; set; }
}

/// <summary>
/// Job data of <see cref="Jobs.WebScrapeJob"/>.
/// </summary>
public class WebScrapeJobData
{
    /// <summary>
    /// The page to read.
    /// </summary>
    [Required]
    [Description("The page to scrape")]
    public string Url { get; set; }

    /// <summary>
    /// How the page is loaded.
    /// </summary>
    [DefaultValue(ScrapeRenderMode.Auto)]
    [Description("Auto (HTTP, then the browser when required data is missing), Http, or Browser (runs JavaScript)")]
    public ScrapeRenderMode Render { get; set; } = ScrapeRenderMode.Auto;

    /// <summary>
    /// Single values of the page.
    /// </summary>
    [Description("Values of the page: name -> selector, e.g. { \"title\": \"h1\", \"price\": { \"selector\": \".price\", \"type\": \"Number\" } }")]
    public Dictionary<string, ScrapeField> Fields { get; set; } = [];

    /// <summary>
    /// A list of repeating elements.
    /// </summary>
    [Description("A list of repeating elements (product cards, rows) read into objects")]
    public ScrapeItems Items { get; set; }

    /// <summary>
    /// Following next-page links; items of every page are collected.
    /// </summary>
    [Description("Follow next-page links and collect the items of every page")]
    public ScrapePagination Pagination { get; set; }

    /// <summary>
    /// Fields that must have a value; the job fails (or, in Auto, tries the browser) when one is empty.
    /// </summary>
    [Description("Fields that must have a value; Auto falls back to the browser, otherwise the job fails")]
    public List<string> RequiredFields { get; set; } = [];

    /// <summary>
    /// Title, description, canonical URL, Open Graph tags and JSON-LD blocks of the page.
    /// </summary>
    [DefaultValue(true)]
    [Description("Include title, description, canonical URL, Open Graph tags and JSON-LD (schema.org) data")]
    public bool IncludeMetadata { get; set; } = true;

    /// <summary>
    /// The readable text of the page, for an AI step after this one.
    /// </summary>
    [DefaultValue(false)]
    [Description("Include the readable text of the page (for an AI step to read)")]
    public bool IncludeText { get; set; }

    /// <summary>
    /// The HTML of the page.
    /// </summary>
    [DefaultValue(false)]
    [Description("Include the page's HTML")]
    public bool IncludeHtml { get; set; }

    /// <summary>
    /// Longest text or HTML kept in the result.
    /// </summary>
    [DefaultValue(100_000)]
    [Description("Longest text or HTML kept in the result, in characters")]
    public int MaxContentLength { get; set; } = 100_000;

    /// <summary>
    /// Request headers.
    /// </summary>
    [Description("Extra request headers, e.g. Cookie or Authorization")]
    public Dictionary<string, string> Headers { get; set; }

    /// <summary>
    /// User agent; a current desktop Chrome when empty.
    /// </summary>
    [Description("User-Agent header; a desktop Chrome one when empty")]
    public string UserAgent { get; set; }

    /// <summary>
    /// Accept-Language header.
    /// </summary>
    [DefaultValue("en-US,en;q=0.9")]
    [Description("Accept-Language header, e.g. tr-TR,tr;q=0.9")]
    public string AcceptLanguage { get; set; } = "en-US,en;q=0.9";

    /// <summary>
    /// Time a page may take.
    /// </summary>
    [DefaultValue(30)]
    [Description("Seconds a page may take to load")]
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Attempts for a page on a timeout, 429 or 5xx.
    /// </summary>
    [DefaultValue(3)]
    [Description("Attempts per page on timeouts, 429 and 5xx answers")]
    public int MaxAttempts { get; set; } = 3;

    /// <summary>
    /// Browser options.
    /// </summary>
    [Description("Options for pages rendered in the browser")]
    public ScrapeBrowserOptions Browser { get; set; }

    /// <summary>
    /// A browser of the job's own instead of the worker's, e.g. the endpoint a StartServiceContainerJob step returned.
    /// Only addresses in HttpWorker:Browser:AllowedEndpoints are accepted.
    /// </summary>
    [Description("A browser of this job instead of the worker's, e.g. {{ steps.browser.result.endpoint }} (the worker must allow it in HttpWorker:Browser:AllowedEndpoints)")]
    public string BrowserEndpoint { get; set; }
}

/// <summary>
/// Reads a field written as a string (<c>"selector"</c> or <c>"selector @attribute"</c>) or as an object.
/// </summary>
public sealed class ScrapeFieldConverter : JsonConverter<ScrapeField>
{
    /// <inheritdoc/>
    public override ScrapeField Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
            return Parse(reader.GetString());

        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("A field is a selector text or an object with a selector.");

        var field = new ScrapeField();

        using var document = JsonDocument.ParseValue(ref reader);

        foreach (var property in document.RootElement.EnumerateObject())
        {
            switch (property.Name.ToLowerInvariant())
            {
                case "selector": field.Selector = property.Value.GetString(); break;
                case "attribute": field.Attribute = property.Value.GetString(); break;
                case "all": field.All = property.Value.ValueKind == JsonValueKind.True; break;
                case "regex": field.Regex = property.Value.GetString(); break;
                case "type":
                    field.Type = property.Value.ValueKind == JsonValueKind.Number
                        ? (ScrapeValueType)property.Value.GetInt32()
                        : Enum.TryParse<ScrapeValueType>(property.Value.GetString(), true, out var type) ? type : throw new JsonException($"Unknown field type '{property.Value.GetString()}'. Use String, Number, Url, Exists or Html.");
                    break;
            }
        }

        // "a @href" in the selector of an object is read the same as in the short form.
        if (field.Attribute == null && field.Selector != null)
        {
            var parsed = Parse(field.Selector);

            field.Selector = parsed.Selector;
            field.Attribute = parsed.Attribute;
        }

        return field;
    }

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, ScrapeField value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("selector", value.Selector);

        if (value.Attribute != null)
            writer.WriteString("attribute", value.Attribute);

        if (value.All)
            writer.WriteBoolean("all", true);

        writer.WriteString("type", value.Type.ToString());

        if (value.Regex != null)
            writer.WriteString("regex", value.Regex);

        writer.WriteEndObject();
    }

    /// <summary>The short form: <c>"selector"</c> or <c>"selector @attribute"</c>.</summary>
    public static ScrapeField Parse(string text)
    {
        text = text?.Trim() ?? "";

        var at = text.LastIndexOf(" @", StringComparison.Ordinal);

        if (at < 0 && text.StartsWith('@'))
            return new ScrapeField { Selector = "", Attribute = text[1..].Trim() };

        return at < 0
            ? new ScrapeField { Selector = text }
            : new ScrapeField { Selector = text[..at].Trim(), Attribute = text[(at + 2)..].Trim() };
    }
}
