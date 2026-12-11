using Milvasoft.Interception.Decorator;

namespace Milvaion.Application.Utils.Attributes;

/// <summary>
/// Specifies that the method marked with this attribute will be added to as activity to database by the <see cref="UserActivityLogInterceptor"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public class UserActivityTrackAttribute(UserActivity activity) : DecorateAttribute(typeof(UserActivityLogInterceptor))
{
    /// <summary>
    /// Activity type.
    /// </summary>
    public UserActivity Activity { get; set; } = activity;

    /// <summary>
    /// Whether the request is written to the details of the row, with its secrets masked. Turn it off for requests that
    /// carry secrets in properties whose names do not say so.
    /// </summary>
    public bool RecordRequest { get; set; } = true;

    /// <summary>
    /// Kind of the record the activity is about. Null to take it from the name of the activity.
    /// </summary>
    public string TargetType { get; set; }

    /// <summary>
    /// Name of a request property that holds the caller's name, for activities done before the caller is signed in (login).
    /// </summary>
    public string ActorProperty { get; set; }

    /// <summary>
    /// Activity written when the call does not succeed, such as <see cref="UserActivity.LoginFailed"/>. The same as
    /// <see cref="Activity"/> unless set; when it differs, at most 30 failures a minute are written per caller and address.
    /// </summary>
    public UserActivity FailureActivity { get; set; } = activity;
}
