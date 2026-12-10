namespace Milvaion.Api.Grpc;

/// <summary>
/// The gRPC worker gateway (<c>WorkerGateway:Grpc</c>). Off unless enabled. It serves the same workers as the HTTP worker
/// gateway, so it also needs <c>MilvaionConfig:Transport:Type=Postgres</c>; on another transport it answers UNAVAILABLE.
/// </summary>
public sealed class WorkerGatewayGrpcOptions
{
    /// <summary>
    /// Configuration section.
    /// </summary>
    public const string SectionKey = "WorkerGateway:Grpc";

    /// <summary>
    /// Whether the gRPC endpoint is mapped. Default: false.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Largest frame accepted and sent, in bytes. Default: 16 MiB. A job body or a batch of logs larger than this ends the stream.
    /// </summary>
    public int MaxMessageBytes { get; set; } = 16 * 1024 * 1024;

    /// <summary>
    /// The server ends a stream after this many minutes (plus up to 10% jitter); the worker reconnects and its API key is
    /// checked again, so a revoked key does not keep a stream open. 0 = never. Default: 30.
    /// </summary>
    public int MaxStreamMinutes { get; set; } = 30;

    /// <summary>
    /// How long one lease request waits on the queue before it is made again, in seconds (1 to 30). Default: 20.
    /// A new credit or a change of the excluded job types interrupts the wait.
    /// </summary>
    public int LeaseWaitSeconds { get; set; } = 20;

    /// <summary>
    /// How long one wait for cancellations lasts before the running occurrences are asked for again, in seconds (1 to 30). Default: 20.
    /// </summary>
    public int CancellationWaitSeconds { get; set; } = 20;

    /// <summary>
    /// After the server drains a stream (shutdown or its maximum age), how long it still serves the worker's settlements
    /// and status updates before it ends the call, in seconds. Default: 10.
    /// </summary>
    public int DrainGraceSeconds { get; set; } = 10;

    /// <summary>
    /// How long the server waits for the Hello frame of a new stream, in seconds. Default: 30.
    /// </summary>
    public int HelloTimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Most credits (free slots) a worker instance may hold on one stream. Default: 1000.
    /// </summary>
    public int MaxCreditsPerStream { get; set; } = 1000;
}
