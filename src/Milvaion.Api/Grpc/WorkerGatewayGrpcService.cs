using Grpc.Core;
using Microsoft.Extensions.Options;
using Milvaion.Api.Utils;
using Milvaion.Application.Utils.Attributes;
using Milvaion.Infrastructure.Services.Postgres;
using Milvasoft.Milvaion.Sdk.Grpc;
using System.Globalization;

namespace Milvaion.Api.Grpc;

/// <summary>
/// The worker gateway over gRPC: one bidirectional stream per worker instance (Protos/worker_gateway.proto in the SDK).
/// Authenticated and authorized like the HTTP gateway (an API key with <c>WorkerGateway.Connect</c>, X-ApiKey metadata)
/// and served by the same <see cref="IWorkerGatewayOperations"/>.
/// </summary>
[Auth(PermissionCatalog.WorkerGateway.Connect, AuthenticationSchemes = ApiKeyAuthenticationDefaults.AuthenticationScheme)]
public sealed class WorkerGatewayGrpcService(IServiceProvider serviceProvider,
                                             IOptions<WorkerGatewayGrpcOptions> options,
                                             IHostApplicationLifetime lifetime,
                                             ILogger<WorkerGatewayGrpcService> logger) : WorkerGateway.WorkerGatewayBase
{
    /// <inheritdoc/>
    public override async Task Connect(IAsyncStreamReader<WorkerFrame> requestStream, IServerStreamWriter<GatewayFrame> responseStream, ServerCallContext context)
    {
        var caller = GetCaller(context);
        var gateway = GetGateway();

        await new WorkerGatewayStreamSession(caller, gateway, options.Value, lifetime, logger).RunAsync(requestStream, responseStream, context.CancellationToken);
    }

    /// <inheritdoc/>
    public override Task<PingReply> Ping(PingRequest request, ServerCallContext context)
    {
        GetCaller(context);

        return Task.FromResult(new PingReply { LeaseSeconds = GetGateway().LeaseSeconds });
    }

    /// <summary>
    /// The API key of the call. Users' tokens are refused, as on the HTTP gateway.
    /// </summary>
    internal static GatewayCaller GetCaller(ServerCallContext context)
    {
        var user = context.GetHttpContext().User;

        if (!int.TryParse(user.FindFirst(ApiKeyAuthenticationDefaults.ApiKeyIdClaimName)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var apiKeyId)
            || !int.TryParse(user.FindFirst(ApiKeyAuthenticationDefaults.ApiKeyProjectIdClaimName)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var projectId))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "The worker gateway accepts API keys only."));
        }

        return new GatewayCaller(apiKeyId, projectId);
    }

    // The gateway service is registered only with the PostgreSQL transport.
    private IWorkerGatewayOperations GetGateway() => serviceProvider.GetService<IWorkerGatewayOperations>()
                                                     ?? serviceProvider.GetService<WorkerGatewayService>()
                                                     ?? throw new RpcException(new Status(StatusCode.Unavailable, "The worker gateway needs MilvaionConfig:Transport:Type=Postgres or RabbitMQ."));
}

/// <summary>
/// Registration of the gRPC worker gateway.
/// </summary>
public static class WorkerGatewayGrpcExtensions
{
    /// <summary>
    /// Adds gRPC and the gateway's options when <c>WorkerGateway:Grpc:Enabled</c> is true.
    /// </summary>
    public static IServiceCollection AddWorkerGatewayGrpc(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(WorkerGatewayGrpcOptions.SectionKey);
        var settings = section.Get<WorkerGatewayGrpcOptions>() ?? new WorkerGatewayGrpcOptions();

        services.Configure<WorkerGatewayGrpcOptions>(section);

        if (!settings.Enabled)
            return services;

        var maxMessageBytes = Math.Max(64 * 1024, settings.MaxMessageBytes);

        services.AddGrpc().AddServiceOptions<WorkerGatewayGrpcService>(grpc =>
        {
            grpc.MaxReceiveMessageSize = maxMessageBytes;
            grpc.MaxSendMessageSize = maxMessageBytes;

            // The worker's own messages say what went wrong; internal errors stay in the API's log.
            grpc.EnableDetailedErrors = false;
        });

        return services;
    }

    /// <summary>
    /// Maps the gateway at <c>/milvaion.worker.v1.WorkerGateway/</c> (under the base path, if there is one) when it is enabled.
    /// </summary>
    public static IEndpointRouteBuilder MapWorkerGatewayGrpc(this IEndpointRouteBuilder endpoints, IConfiguration configuration)
    {
        if (configuration.GetSection(WorkerGatewayGrpcOptions.SectionKey).Get<WorkerGatewayGrpcOptions>()?.Enabled == true)
            endpoints.MapGrpcService<WorkerGatewayGrpcService>();

        return endpoints;
    }
}
