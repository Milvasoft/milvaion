using System.Collections;
using System.Reflection;

namespace Milvaion.Application.Audit;

/// <summary>
/// Tells what record an activity was about: its kind from the name of the activity, its id from the response or the request.
/// </summary>
public static class AuditTargets
{
    private const int _maxLength = 128;

    // Words an activity starts with, before the kind of record it acts on.
    private static readonly string[] _verbs =
    [
        "Create", "Update", "Delete", "Remove", "Save", "Set", "Test", "Trigger", "Cancel", "Rotate", "Revoke", "Archive",
        "Restore", "Move", "Import", "Apply", "Discard", "Publish", "Resolve", "Rerun", "Reschedule", "Approve", "Reject",
        "Push", "Pull", "Switch", "Enable", "Disable", "Upload", "Run", "Send", "Reset", "Change", "Mark", "Retry", "Bulk"
    ];

    private static readonly HashSet<string> _notTargets = new(StringComparer.OrdinalIgnoreCase)
    {
        "ProjectId", "DeviceId", "CorrelationId", "TenantId", "LanguageId", "RequestId", "TraceId", "ParentId", "KeyId"
    };

    /// <summary>
    /// The kind of record of an activity: "CreateScheduledJob" is about a ScheduledJob, "PushToGit" about Git.
    /// </summary>
    public static string TypeOf(UserActivity activity)
    {
        var name = activity.ToString();

        foreach (var verb in _verbs)
        {
            if (name.Length > verb.Length && name.StartsWith(verb, StringComparison.Ordinal) && char.IsUpper(name[verb.Length]))
            {
                var rest = name[verb.Length..];

                foreach (var joint in new[] { "To", "From", "For" })
                    if (rest.Length > joint.Length && rest.StartsWith(joint, StringComparison.Ordinal) && char.IsUpper(rest[joint.Length]))
                        return rest[joint.Length..];

                return rest;
            }
        }

        return null;
    }

    /// <summary>
    /// The id of the record: a created record's id from the response, otherwise the id the request names.
    /// </summary>
    public static string IdOf(object request, object responseData)
    {
        if (IsId(responseData))
            return Format(responseData);

        if (request is null)
            return null;

        var properties = request.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);

        var id = properties.FirstOrDefault(p => p.Name == "Id" && p.GetIndexParameters().Length == 0);

        if (id is not null && Read(id, request) is { } value)
            return value;

        foreach (var property in properties)
        {
            if (property.GetIndexParameters().Length > 0 || _notTargets.Contains(property.Name))
                continue;

            if (!(property.Name.EndsWith("Id", StringComparison.Ordinal) || property.Name.EndsWith("Ids", StringComparison.Ordinal)))
                continue;

            if (Read(property, request) is { } found)
                return found;
        }

        return null;
    }

    private static string Read(PropertyInfo property, object owner)
    {
        object value;

        try
        {
            value = property.GetValue(owner);
        }
        catch (TargetInvocationException)
        {
            return null;
        }

        if (IsId(value))
            return Format(value);

        if (value is IEnumerable items and not string)
        {
            var ids = items.Cast<object>().Where(IsId).Select(Format).Take(20).ToList();

            return ids.Count == 0 ? null : Cut(string.Join(",", ids));
        }

        return null;
    }

    private static bool IsId(object value) => value switch
    {
        Guid g => g != Guid.Empty,
        int i => i != 0,
        long l => l != 0,
        short s => s != 0,
        string s => !string.IsNullOrWhiteSpace(s) && s.Length <= _maxLength,
        _ => false
    };

    private static string Format(object value) => Cut(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture));

    private static string Cut(string value) => value.Length <= _maxLength ? value : value[.._maxLength];
}
