using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Milvaion.Operator.Reconciliation;
using Milvaion.Operator.Resources;

namespace Milvaion.Operator.Appliers;

/// <summary>
/// An exclusion calendar as the API takes it.
/// </summary>
public sealed record CalendarBody
{
    /// <summary>Id; only for an update.</summary>
    public Guid? Id { get; init; }

    /// <summary>Name, unique in the project.</summary>
    public string Name { get; init; }

    /// <summary>Description.</summary>
    public string Description { get; init; }

    /// <summary>Single excluded dates.</summary>
    public List<DateOnly> Dates { get; init; } = [];

    /// <summary>Excluded ranges, both ends inclusive.</summary>
    public List<CalendarRange> DateRanges { get; init; } = [];

    /// <summary>Excluded weekdays, 0 = Sunday ... 6 = Saturday.</summary>
    public List<int> Weekdays { get; init; } = [];
}

/// <summary>
/// An excluded date range.
/// </summary>
public sealed record CalendarRange
{
    /// <summary>First day.</summary>
    public DateOnly Start { get; init; }

    /// <summary>Last day.</summary>
    public DateOnly End { get; init; }

    /// <summary>Optional label.</summary>
    public string Label { get; init; }
}

/// <summary>
/// Applies <c>MilvaionCalendar</c> resources through the exclusion calendar endpoints. The CLI has no calendar kind, so
/// this is the one kind the operator applies itself.
/// </summary>
/// <remarks>
/// A calendar is found by the id in the resource's status, then by name. A calendar of the same name made in the
/// dashboard is adopted. Calendars have no tags, so only a calendar whose id the status holds is deleted with the
/// resource.
/// </remarks>
public sealed class CalendarApplier(MilvaionApiClient api) : IMilvaionApplier
{
    private const string Path = "/exclusioncalendars";

    private static readonly string[] _keys = ["description", "dates", "dateRanges", "weekdays"];

    /// <inheritdoc/>
    public string Render(MilvaionResource resource) => JsonSerializer.Serialize(Parse(resource), MilvaionJson.Options);

    /// <summary>
    /// The calendar the resource describes. Throws <see cref="ApplyException"/> for an invalid spec.
    /// </summary>
    public static CalendarBody Parse(MilvaionResource resource)
    {
        var spec = resource.Spec;
        var unknown = spec.Select(p => p.Key).Where(k => !_keys.Contains(k)).ToList();

        if (unknown.Count > 0)
            throw new ApplyException($"spec: unknown field(s) {string.Join(", ", unknown)}; a calendar has {string.Join(", ", _keys)}.");

        var dates = new List<DateOnly>();

        foreach (var d in Array(spec, "dates"))
            dates.Add(ParseDate(d, "dates"));

        var ranges = new List<CalendarRange>();

        foreach (var r in Array(spec, "dateRanges"))
        {
            if (r is not JsonObject o)
                throw new ApplyException("spec.dateRanges: each item needs start and end.");

            var start = ParseDate(o["start"], "dateRanges.start");
            var end = ParseDate(o["end"], "dateRanges.end");

            if (end < start)
                throw new ApplyException($"spec.dateRanges: {end:yyyy-MM-dd} is before {start:yyyy-MM-dd}.");

            ranges.Add(new CalendarRange { Start = start, End = end, Label = o["label"]?.ToString() });
        }

        var weekdays = new List<int>();

        foreach (var w in Array(spec, "weekdays"))
            weekdays.Add(ParseWeekday(w));

        return new CalendarBody
        {
            Name = resource.MilvaionName,
            Description = spec["description"]?.ToString(),
            Dates = [.. dates.Distinct().Order()],
            DateRanges = [.. ranges.OrderBy(r => r.Start).ThenBy(r => r.End)],
            Weekdays = [.. weekdays.Distinct().Order()],
        };
    }

    /// <inheritdoc/>
    public async Task<ApplyResult> ApplyAsync(MilvaionResource resource, CancellationToken cancellationToken)
    {
        var desired = Parse(resource);
        var current = await FindAsync(resource, desired.Name, cancellationToken);

        if (current is null)
        {
            var created = await api.SendAsync(HttpMethod.Post, $"{Path}/calendar", desired, cancellationToken);

            return new ApplyResult($"created calendar {desired.Name}", created?.ToString());
        }

        if (SameAs(current, desired))
            return new ApplyResult($"calendar {desired.Name} up to date", current.Id?.ToString());

        await api.SendAsync(HttpMethod.Put, $"{Path}/calendar", desired with { Id = current.Id }, cancellationToken);

        return new ApplyResult($"updated calendar {desired.Name}", current.Id?.ToString());
    }

    /// <inheritdoc/>
    public async Task DeleteAsync(MilvaionResource resource, CancellationToken cancellationToken)
    {
        // Never applied: nothing of ours to delete.
        if (!Guid.TryParse(resource.Status?.MilvaionId, out var id))
            return;

        if (await GetAsync(id, cancellationToken) is null)
            return;

        await api.SendAsync(HttpMethod.Delete, $"{Path}/calendar?CalendarId={id}", null, cancellationToken);
    }

    private async Task<CalendarBody> FindAsync(MilvaionResource resource, string name, CancellationToken cancellationToken)
    {
        if (Guid.TryParse(resource.Status?.MilvaionId, out var known) && await GetAsync(known, cancellationToken) is { } byId)
            return byId;

        var list = await api.SendAsync(HttpMethod.Patch, Path, new { searchTerm = name, pageNumber = 1, rowCount = 100 }, cancellationToken);

        var match = (list as JsonArray ?? [])
            .OfType<JsonObject>()
            .FirstOrDefault(c => string.Equals(c["name"]?.ToString()?.Trim(), name, StringComparison.OrdinalIgnoreCase));

        return match is not null && Guid.TryParse(match["id"]?.ToString(), out var id) ? await GetAsync(id, cancellationToken) : null;
    }

    private async Task<CalendarBody> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var data = await api.SendAsync(HttpMethod.Get, $"{Path}/calendar?CalendarId={id}", null, cancellationToken);

        return data is JsonObject o ? o.Deserialize<CalendarBody>(MilvaionJson.Options) : null;
    }

    /// <summary>Whether the calendar in Milvaion already matches.</summary>
    public static bool SameAs(CalendarBody current, CalendarBody desired)
        => current.Name == desired.Name
           && (current.Description ?? string.Empty) == (desired.Description ?? string.Empty)
           && (current.Dates ?? []).Distinct().Order().SequenceEqual(desired.Dates)
           && (current.Weekdays ?? []).Distinct().Order().SequenceEqual(desired.Weekdays)
           && (current.DateRanges ?? []).OrderBy(r => r.Start).ThenBy(r => r.End).Select(r => r with { Label = string.IsNullOrEmpty(r.Label) ? null : r.Label })
                                          .SequenceEqual(desired.DateRanges.Select(r => r with { Label = string.IsNullOrEmpty(r.Label) ? null : r.Label }));

    private static IEnumerable<JsonNode> Array(JsonObject spec, string key) => spec[key] switch
    {
        null => [],
        JsonArray a => a,
        _ => throw new ApplyException($"spec.{key} must be a list."),
    };

    private static DateOnly ParseDate(JsonNode node, string field)
    {
        var text = node?.ToString();

        return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : throw new ApplyException($"spec.{field}: '{text}' is not a date (yyyy-MM-dd).");
    }

    private static int ParseWeekday(JsonNode node)
    {
        var text = node?.ToString()?.Trim();

        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n is >= 0 and <= 6)
            return n;

        foreach (var day in Enum.GetValues<DayOfWeek>())
        {
            var name = day.ToString();

            if (string.Equals(text, name, StringComparison.OrdinalIgnoreCase) || string.Equals(text, name[..3], StringComparison.OrdinalIgnoreCase))
                return (int)day;
        }

        throw new ApplyException($"spec.weekdays: '{text}' is not a weekday (0-6, 0 = Sunday, or a name such as Saturday).");
    }
}
