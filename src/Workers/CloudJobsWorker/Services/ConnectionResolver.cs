using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Collections;
using System.Reflection;

namespace CloudJobsWorker.Services;

/// <summary>
/// Picks the connection a job uses: a named connection of the worker's configuration, the job's own connection fields,
/// or the named one with the job's fields laid over it.
/// </summary>
public static class ConnectionResolver
{
    /// <summary>
    /// Name of the attribute that marks where a connection points (host, URL, TLS). A job's inline fields may not change those
    /// of a named connection, so the named connection's credentials are never sent somewhere else.
    /// </summary>
    public const string EndpointAttributeName = "ConnectionEndpointAttribute";

    /// <summary>
    /// The connection to use.
    /// </summary>
    /// <param name="transport">Transport name, for messages.</param>
    /// <param name="configured">Connections of the worker configuration.</param>
    /// <param name="connectionName">Name the job gave, or empty.</param>
    /// <param name="inline">Connection fields of the job data, or null.</param>
    /// <param name="allowInline">Whether job data may carry connection fields.</param>
    /// <exception cref="PermanentJobException">The name is unknown, inline fields are not allowed, or there is no connection at all.</exception>
    public static T Resolve<T>(string transport, IReadOnlyDictionary<string, T> configured, string connectionName, T inline, bool allowInline) where T : class, new()
    {
        T named = null;

        if (!string.IsNullOrWhiteSpace(connectionName))
        {
            var key = connectionName.Trim();

            named = configured?.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase)).Value;

            if (named == null)
            {
                var available = configured == null || configured.Count == 0 ? "none configured" : string.Join(", ", configured.Keys);

                throw new PermanentJobException($"{transport} connection '{key}' is not configured on this worker. Available: {available}");
            }
        }

        var hasInline = inline != null && HasAnyValue(inline);

        if (hasInline && !allowInline)
            throw new PermanentJobException($"This worker does not allow connection fields in job data (AllowInlineConnections is false). Use a configured {transport} connection.");

        if (named == null && !hasInline)
        {
            // A single configured connection is the obvious default.
            if (configured is { Count: 1 })
                return Clone(configured.First().Value);

            throw new PermanentJobException($"No {transport} connection: set ConnectionName to a configured connection or fill Connection in the job data.");
        }

        if (named == null)
            return Clone(inline);

        if (hasInline && ChangedEndpoint(named, inline) is { } field)
            throw new PermanentJobException($"Connection.{field} cannot change where the {transport} connection '{connectionName.Trim()}' points: its credentials stay with its own endpoint. Leave ConnectionName empty to use a connection of your own.");

        return hasInline ? Merge(named, inline) : Clone(named);
    }

    /// <summary>
    /// The first endpoint field (marked <c>[ConnectionEndpoint]</c>) that <paramref name="overrides"/> sets to something other
    /// than <paramref name="baseline"/> has, or null.
    /// </summary>
    public static string ChangedEndpoint<T>(T baseline, T overrides) where T : class
    {
        foreach (var property in Properties<T>().Where(p => p.GetCustomAttributes(true).Any(a => a.GetType().Name == EndpointAttributeName)))
        {
            var value = property.GetValue(overrides);

            if (!IsSet(value))
                continue;

            var current = property.GetValue(baseline);

            if (value is IDictionary<string, string> extra)
            {
                var existing = current as IDictionary<string, string>;

                if (extra.Any(e => existing == null || !existing.TryGetValue(e.Key, out var v) || v != e.Value))
                    return property.Name;

                continue;
            }

            var same = value is string text
                ? string.Equals(text.Trim(), (current as string)?.Trim(), StringComparison.OrdinalIgnoreCase)
                : Equals(value, current);

            if (!same)
                return property.Name;
        }

        return null;
    }

    /// <summary>
    /// A copy of <paramref name="baseline"/> with every field that <paramref name="overrides"/> sets replaced. Dictionaries are
    /// combined, the override's entries winning.
    /// </summary>
    public static T Merge<T>(T baseline, T overrides) where T : class, new()
    {
        var result = Clone(baseline);

        if (overrides == null)
            return result;

        foreach (var property in Properties<T>())
        {
            var value = property.GetValue(overrides);

            if (!IsSet(value))
                continue;

            if (value is IDictionary<string, string> extra)
            {
                var combined = property.GetValue(result) is IDictionary<string, string> existing
                    ? new Dictionary<string, string>(existing, StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                foreach (var (k, v) in extra)
                    combined[k] = v;

                property.SetValue(result, combined);
            }
            else
            {
                property.SetValue(result, value);
            }
        }

        return result;
    }

    private static T Clone<T>(T source) where T : class, new()
    {
        var copy = new T();

        if (source == null)
            return copy;

        foreach (var property in Properties<T>())
        {
            var value = property.GetValue(source);

            if (value is IDictionary<string, string> dictionary)
                value = new Dictionary<string, string>(dictionary, StringComparer.OrdinalIgnoreCase);

            property.SetValue(copy, value);
        }

        return copy;
    }

    private static bool HasAnyValue<T>(T connection) => Properties<T>().Any(p => IsSet(p.GetValue(connection)));

    private static bool IsSet(object value) => value switch
    {
        null => false,
        string text => !string.IsNullOrWhiteSpace(text),
        ICollection collection => collection.Count > 0,
        _ => true
    };

    private static IEnumerable<PropertyInfo> Properties<T>() => typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanRead && p.CanWrite);
}
