using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Audit;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Helpers;
using Milvasoft.Interception.Decorator;

namespace Milvaion.Application.Utils.Aspects.UserActivityLogAspect;

/// <summary>
/// Writes a row to the audit log for every call of a method marked with <see cref="UserActivityTrackAttribute"/>: a
/// success, a failed response (validation, not found, refused) or an exception.
/// </summary>
/// <param name="serviceProvider"></param>
public partial class UserActivityLogInterceptor(IServiceProvider serviceProvider) : IMilvaInterceptor
{
    private readonly IServiceProvider _serviceProvider = serviceProvider;

    /// <inheritdoc/>
    public int InterceptionOrder { get; set; } = 999;

    /// <inheritdoc/>
    public async Task OnInvoke(Call call)
    {
        try
        {
            await call.NextAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The type only: the message of an unexpected exception may carry anything.
            await RecordAsync(call, success: false, data: null, reason: $"Error: {ex.GetType().Name}");
            throw;
        }

        if (!call.ReturnType.CanAssignableTo(typeof(IResponse<>)) || call.ReturnValue is not IResponse response)
            return;

        if (response.IsSuccess && call.ReturnType.CanAssignableTo(typeof(IHasMetadata)))
        {
            var metaResponse = call.ReturnValue as IHasMetadata;

            if (metaResponse?.GetResponseDataTypePair().Data is IHasActiviyLogDecision activityDecision && !activityDecision.ShouldLogActivity)
                return;
        }

        var data = call.ReturnValue.GetType().GetProperty(nameof(IResponse<object>.Data))?.GetValue(call.ReturnValue);

        await RecordAsync(call, response.IsSuccess, data, response.IsSuccess ? null : SafeMessages(response));
    }

    private async Task RecordAsync(Call call, bool success, object data, string reason)
    {
        try
        {
            var attribute = call.GetInterceptorAttribute<UserActivityTrackAttribute>();
            var request = call.Arguments.Length > 0 ? call.Arguments[0] : null;
            var failureActivity = !success && attribute.FailureActivity != attribute.Activity;

            await _serviceProvider.GetRequiredService<IAuditTrail>().RecordAsync(new AuditRecord
            {
                Activity = failureActivity ? attribute.FailureActivity : attribute.Activity,
                Outcome = success ? AuditOutcome.Success : AuditOutcome.Failed,
                UserName = ActorFrom(request, attribute.ActorProperty),
                TargetType = attribute.TargetType ?? AuditTargets.TypeOf(attribute.Activity),
                TargetId = AuditTargets.IdOf(request, success ? data : null),
                Request = attribute.RecordRequest ? request : null,
                Reason = reason,
                ThrottlePerMinute = failureActivity ? 30 : 0
            });
        }
        catch (Exception ex)
        {
            // Reported but not rethrown, because the log should not affect the main process.
            _serviceProvider.GetService<IMilvaLogger>()?.Warning(ex, "Failed to write the user activity log");
        }
    }

    private static string ActorFrom(object request, string property)
    {
        if (request is null || string.IsNullOrEmpty(property))
            return null;

        return request.GetType().GetProperty(property)?.GetValue(request) is string name && !string.IsNullOrWhiteSpace(name) ? name.Trim() : null;
    }

    private static string SafeMessages(IResponse response)
    {
        try
        {
            var text = response.MessagesToString(" ");

            return string.IsNullOrWhiteSpace(text) ? $"Status {response.StatusCode}" : text;
        }
        catch (Exception)
        {
            return $"Status {response.StatusCode}";
        }
    }
}
