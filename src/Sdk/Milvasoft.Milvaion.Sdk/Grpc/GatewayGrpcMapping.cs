using Google.Protobuf;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Models;
using System.Text.Json;

namespace Milvasoft.Milvaion.Sdk.Grpc;

/// <summary>
/// Converts between the frames of the gRPC worker gateway and the models of the HTTP worker gateway, which the API serves
/// both with. Both sides use it, so a field cannot be mapped one way only.
/// </summary>
public static class GatewayGrpcMapping
{
    /// <summary>
    /// A leased job as a frame.
    /// </summary>
    public static JobDispatch ToFrame(this GatewayJob job) => new()
    {
        Id = job.Id,
        LeaseId = job.LeaseId.ToString(),
        OccurrenceId = job.OccurrenceId.ToString(),
        RetryCount = job.RetryCount,
        Redelivered = job.Redelivered,
        Body = job.Body ?? string.Empty
    };

    /// <summary>
    /// A dispatched job as the HTTP gateway hands it out.
    /// </summary>
    public static GatewayJob ToModel(this JobDispatch frame) => new()
    {
        Id = frame.Id,
        LeaseId = ParseGuid(frame.LeaseId),
        OccurrenceId = ParseGuid(frame.OccurrenceId),
        RetryCount = frame.RetryCount,
        Redelivered = frame.Redelivered,
        Body = frame.Body
    };

    /// <summary>
    /// A settlement as a frame. The worker id is the stream's.
    /// </summary>
    public static Settle ToFrame(this GatewaySettleRequest request) => new()
    {
        Id = request.Id,
        LeaseId = request.LeaseId.ToString(),
        Settlement = (Settlement)(int)request.Settlement,
        RetryCount = request.RetryCount,
        MaxRetries = request.MaxRetries,
        DelaySeconds = request.DelaySeconds,
        Exception = request.Exception ?? string.Empty,
        Status = (int)request.Status
    };

    /// <summary>
    /// A settlement frame as the HTTP gateway takes it.
    /// </summary>
    public static GatewaySettleRequest ToModel(this Settle frame, string workerId) => new()
    {
        WorkerId = workerId,
        Id = frame.Id,
        LeaseId = ParseGuid(frame.LeaseId),
        Settlement = Enum.IsDefined((GatewaySettlement)(int)frame.Settlement) ? (GatewaySettlement)(int)frame.Settlement : (GatewaySettlement)(-1),
        RetryCount = frame.RetryCount,
        MaxRetries = frame.MaxRetries,
        DelaySeconds = frame.DelaySeconds,
        Exception = string.IsNullOrEmpty(frame.Exception) ? null : frame.Exception,
        Status = frame.Status == 0 ? JobOccurrenceStatus.Failed : (JobOccurrenceStatus)frame.Status
    };

    /// <summary>
    /// Leases to renew as a frame.
    /// </summary>
    public static Renew ToFrame(this IEnumerable<GatewayLease> leases)
    {
        var frame = new Renew();

        frame.Leases.AddRange(leases.Select(l => new Lease { Id = l.Id, LeaseId = l.LeaseId.ToString() }));

        return frame;
    }

    /// <summary>
    /// A renewal frame as the HTTP gateway takes it.
    /// </summary>
    public static GatewayRenewRequest ToModel(this Renew frame, string workerId) => new()
    {
        WorkerId = workerId,
        Leases = [.. frame.Leases.Select(l => new GatewayLease { Id = l.Id, LeaseId = ParseGuid(l.LeaseId) })]
    };

    /// <summary>
    /// The answer to a renewal as a frame.
    /// </summary>
    public static RenewResult ToFrame(this GatewayRenewResponse response, ulong seq)
    {
        var frame = new RenewResult { Seq = seq, Renewed = response.Renewed };

        frame.Lost.AddRange(response.Lost ?? []);

        return frame;
    }

    /// <summary>
    /// A renewal result as the HTTP gateway answers it.
    /// </summary>
    public static GatewayRenewResponse ToModel(this RenewResult frame) => new() { Renewed = frame.Renewed, Lost = [.. frame.Lost] };

    /// <summary>
    /// Occurrences to stop as a frame.
    /// </summary>
    public static Cancel ToCancelFrame(this IEnumerable<Guid> occurrenceIds)
    {
        var frame = new Cancel();

        frame.OccurrenceIds.AddRange(occurrenceIds.Select(id => id.ToString()));

        return frame;
    }

    /// <summary>
    /// The occurrences of a cancel frame. Ids that are not GUIDs are left out.
    /// </summary>
    public static List<Guid> ToOccurrenceIds(this IEnumerable<string> ids) => [.. ids.Select(id => Guid.TryParse(id, out var guid) ? guid : Guid.Empty).Where(id => id != Guid.Empty)];

    /// <summary>
    /// Serializes a model with the gateway's JSON settings.
    /// </summary>
    public static ByteString ToJson<T>(T value) => ByteString.CopyFrom(JsonSerializer.SerializeToUtf8Bytes(value, GatewayJson.Options));

    /// <summary>
    /// Reads a JSON field with the gateway's JSON settings (names in any case, as the HTTP gateway reads them).
    /// </summary>
    /// <returns>The model, or default when the field is empty.</returns>
    /// <exception cref="JsonException">The field is not the JSON of <typeparamref name="T"/>.</exception>
    public static T FromJson<T>(ByteString json) => json == null || json.IsEmpty ? default : JsonSerializer.Deserialize<T>(json.Span, GatewayJson.Options);

    private static Guid ParseGuid(string value) => Guid.TryParse(value, out var guid) ? guid : Guid.Empty;
}
