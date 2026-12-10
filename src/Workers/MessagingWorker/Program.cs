using MessagingWorker.Jobs;
using MessagingWorker.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Utils;
using Serilog;
using Serilog.Debugging;

// Build host
var builder = Host.CreateApplicationBuilder(args);

// Configure logging
SelfLog.Enable(Console.Error);

builder.Services.AddSerilog((sp, loggerConfig) =>
{
    var workerOptions = sp.GetService(typeof(IOptions<WorkerOptions>)) as IOptions<WorkerOptions>;

    loggerConfig.ReadFrom.Configuration(builder.Configuration)
                .WriteTo.Console()
                .Enrich.WithProperty("Environment", Environment.GetEnvironmentVariable("MILVA_ENV") ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"))
                .Enrich.WithProperty("AppName", workerOptions?.Value?.WorkerId)
                .Enrich.WithProperty("InstanceId", workerOptions?.Value?.InstanceId);

    var seqEnabled = builder.Configuration.GetSection("Logging:Seq:Enabled").Get<bool>();

    if (seqEnabled)
    {
        var seqUri = builder.Configuration.GetSection("Logging:Seq:Uri").Get<string>();

        if (!string.IsNullOrWhiteSpace(seqUri))
            loggerConfig.WriteTo.Seq(seqUri);
    }
});

// Bind and check the messaging options before anything connects
builder.Services.Configure<MessagingWorkerOptions>(builder.Configuration.GetSection(MessagingWorkerOptions.SectionKey));

var messagingOptions = builder.Configuration.GetSection(MessagingWorkerOptions.SectionKey).Get<MessagingWorkerOptions>() ?? new MessagingWorkerOptions();
var problems = messagingOptions.Validate();

if (problems.Count > 0)
    throw new InvalidOperationException($"Invalid {MessagingWorkerOptions.SectionKey} configuration:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");

// Connection names become drop-downs in the job form (must be before AddMilvaionWorkerWithJobs)
JobDataTypeHelper.RegisterDynamicEnumValues(KafkaPublishJobData.ConnectionsKey, messagingOptions.Kafka.Keys);
JobDataTypeHelper.RegisterDynamicEnumValues(RabbitMqPublishJobData.ConnectionsKey, messagingOptions.RabbitMQ.Keys);
JobDataTypeHelper.RegisterDynamicEnumValues(SqsPublishJobData.ConnectionsKey, messagingOptions.Sqs.Keys);
JobDataTypeHelper.RegisterDynamicEnumValues(PubSubPublishJobData.ConnectionsKey, messagingOptions.PubSub.Keys);
JobDataTypeHelper.RegisterDynamicEnumValues(ServiceBusPublishJobData.ConnectionsKey, messagingOptions.ServiceBus.Keys);
JobDataTypeHelper.RegisterDynamicEnumValues(EventHubsPublishJobData.ConnectionsKey, messagingOptions.EventHubs.Keys);
JobDataTypeHelper.RegisterDynamicEnumValues(NatsPublishJobData.ConnectionsKey, messagingOptions.Nats.Keys);
JobDataTypeHelper.RegisterDynamicEnumValues(MqttPublishJobData.ConnectionsKey, messagingOptions.Mqtt.Keys);
JobDataTypeHelper.RegisterDynamicEnumValues(RedisStreamAddJobData.ConnectionsKey, messagingOptions.Redis.Keys);

// Register Worker SDK with auto job discovery and consumer registration
builder.Services.AddMilvaionWorkerWithJobs(builder.Configuration);

// Add health checks
builder.Services.AddFileHealthCheck(builder.Configuration);

// Build and run
var host = builder.Build();

if (messagingOptions.AllowInlineConnections)
    Console.WriteLine("WARNING: MessagingWorker:AllowInlineConnections is true. Jobs can connect to any broker this worker can reach with connection fields of their own.");

return await host.RunMilvaionWorkerAsync();
