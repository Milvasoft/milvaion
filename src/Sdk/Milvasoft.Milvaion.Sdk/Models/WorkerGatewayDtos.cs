using Milvasoft.Milvaion.Sdk.Domain.Enums;
using System.Text.Json;

namespace Milvasoft.Milvaion.Sdk.Models;

/// <summary>
/// Asks the worker gateway for jobs.
/// </summary>
public class GatewayLeaseRequest
{
    /// <summary>Registered worker id.</summary>
    public string WorkerId { get; set; }

    /// <summary>
    /// Instance that asks. The gateway records it as the holder of the leases it hands out, and refuses status updates of
    /// an instance whose lease another instance has taken over. Optional for older workers, which are not fenced.
    /// </summary>
    public string InstanceId { get; set; }

    /// <summary>Most jobs to hand out (1 to 100).</summary>
    public int MaxJobs { get; set; } = 1;

    /// <summary>How long to wait for a job, in seconds (0 to 30).</summary>
    public int WaitSeconds { get; set; }

    /// <summary>Job types that must not be handed out, because their limit on the instance is reached.</summary>
    public List<string> ExcludedJobTypes { get; set; } = [];
}

/// <summary>
/// Jobs handed out by the gateway.
/// </summary>
public class GatewayLeaseResponse
{
    /// <summary>Seconds until a lease that is not renewed expires.</summary>
    public int LeaseSeconds { get; set; }

    /// <summary>The jobs.</summary>
    public List<GatewayJob> Jobs { get; set; } = [];
}

/// <summary>
/// Identifies a leased job.
/// </summary>
public class GatewayLease
{
    /// <summary>Message id.</summary>
    public long Id { get; set; }

    /// <summary>Lease id. Only its holder can settle the job.</summary>
    public Guid LeaseId { get; set; }
}

/// <summary>
/// A leased job.
/// </summary>
public class GatewayJob : GatewayLease
{
    /// <summary>Occurrence id.</summary>
    public Guid OccurrenceId { get; set; }

    /// <summary>Retries already made.</summary>
    public int RetryCount { get; set; }

    /// <summary>Whether an earlier delivery ended without an answer.</summary>
    public bool Redelivered { get; set; }

    /// <summary>The scheduled job as JSON, with secret references resolved.</summary>
    public string Body { get; set; }
}

/// <summary>
/// Renews leases.
/// </summary>
public class GatewayRenewRequest
{
    /// <summary>Registered worker id.</summary>
    public string WorkerId { get; set; }

    /// <summary>Leases to renew.</summary>
    public List<GatewayLease> Leases { get; set; } = [];
}

/// <summary>
/// Result of a renewal.
/// </summary>
public class GatewayRenewResponse
{
    /// <summary>Number of leases that were still held.</summary>
    public int Renewed { get; set; }

    /// <summary>
    /// Message ids of the request whose leases were not held any more: the job has been settled or handed out again,
    /// possibly to another instance. The worker stops such a run; its settle and status updates are refused.
    /// </summary>
    public List<long> Lost { get; set; } = [];
}

/// <summary>
/// What happens to a leased job.
/// </summary>
public enum GatewaySettlement
{
    /// <summary>Finished.</summary>
    Ack = 0,

    /// <summary>Give the job back; it is delivered again at once.</summary>
    Requeue = 1,

    /// <summary>Deliver the job again after <see cref="GatewaySettleRequest.DelaySeconds"/> as the next attempt.</summary>
    Retry = 2,

    /// <summary>Send the job to the failed occurrences.</summary>
    DeadLetter = 3
}

/// <summary>
/// Settles a leased job.
/// </summary>
public class GatewaySettleRequest : GatewayLease
{
    /// <summary>Registered worker id.</summary>
    public string WorkerId { get; set; }

    /// <summary>Outcome.</summary>
    public GatewaySettlement Settlement { get; set; }

    /// <summary>Retry: retries made including the next one. Dead letter: retries made.</summary>
    public int RetryCount { get; set; }

    /// <summary>Allowed retries. 0 on a permanent failure.</summary>
    public int MaxRetries { get; set; }

    /// <summary>Retry: delay before the next attempt.</summary>
    public int DelaySeconds { get; set; }

    /// <summary>Dead letter: the failure.</summary>
    public string Exception { get; set; }

    /// <summary>Dead letter: final status.</summary>
    public JobOccurrenceStatus Status { get; set; } = JobOccurrenceStatus.Failed;
}

/// <summary>
/// Asks which jobs were cancelled.
/// </summary>
public class GatewayCancellationRequest
{
    /// <summary>Registered worker id.</summary>
    public string WorkerId { get; set; }

    /// <summary>Occurrences running on the instance.</summary>
    public List<Guid> OccurrenceIds { get; set; } = [];

    /// <summary>How long to wait for a cancellation, in seconds (0 to 30).</summary>
    public int WaitSeconds { get; set; }
}

/// <summary>
/// Cancelled occurrences.
/// </summary>
public class GatewayCancellationResponse
{
    /// <summary>Occurrences to stop. Ids that do not run on the instance can be ignored.</summary>
    public List<Guid> OccurrenceIds { get; set; } = [];
}

/// <summary>
/// Number of messages the gateway accepted. Messages about occurrences the key may not touch are not counted.
/// </summary>
public class GatewayAcceptedResponse
{
    /// <summary>Accepted messages.</summary>
    public int Accepted { get; set; }
}

/// <summary>
/// JSON settings of the gateway, on both sides.
/// </summary>
public static class GatewayJson
{
    /// <summary>Camel case names, read case-insensitively; enums are numbers.</summary>
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web);
}
