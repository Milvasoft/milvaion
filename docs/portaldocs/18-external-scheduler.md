---
id: external-scheduler
title: External Scheduler Integration
sidebar_position: 18
description: Integrate Quartz.NET, Hangfire, or other external schedulers with Milvaion for unified job monitoring.
---

Milvaion supports integration with external schedulers like **Quartz.NET** and **Hangfire**. This allows you to keep your existing scheduler while gaining Milvaion's powerful monitoring, dashboards, and alerting capabilities.

### Why External Scheduler Integration?

| Scenario | Solution |
|----------|----------|
| **Existing Quartz/Hangfire Infrastructure** | Keep your scheduler, add Milvaion monitoring |
| **Complex Scheduling Needs** | Use Quartz's advanced features (calendars, clustering) |
| **Gradual Migration** | Start with monitoring, migrate jobs later |
| **Multi-Scheduler Environment** | Monitor all schedulers in one dashboard |
| **Regulatory Requirements** | Use battle-tested schedulers for critical jobs |

### How It Works

```
┌─────────────────────────────────────────────────────────────────┐
│                     Your Application                            │
├─────────────────────────────────────────────────────────────────┤
│  ┌─────────────────┐    ┌─────────────────────────────────────┐ │
│  │   Quartz.NET    │───▶   Milvaion.Sdk.Worker.Quartz        │ │
│  │   Scheduler     │    │   ┌───────────────────────────────┐ │ │
│  │                 │    │   │ MilvaionJobListener           │ │ │
│  │ ┌─────────────┐ │    │   │ • JobToBeExecuted → Starting  │ │ │
│  │ │ Your Jobs   │ │    │   │ • JobWasExecuted → Completed  │ │ │
│  │ └─────────────┘ │    │   └───────────────────────────────┘ │ │
│  └─────────────────┘    └──────────────┬──────────────────────┘ │
└────────────────────────────────────────┼────────────────────────┘
                                         │ RabbitMQ
                                         ▼
┌─────────────────────────────────────────────────────────────────┐
│                     Milvaion Server                             │
├─────────────────────────────────────────────────────────────────┤
│  ┌───────────────────────────────────────────────────────────┐  │
│  │ ExternalJobTrackerService                                 │  │
│  │ • Creates ScheduledJob records (IsExternal = true)        │  │
│  │ • Creates JobOccurrence records for each execution        │  │
│  │ • Updates status, duration, result, exception             │  │
│  └───────────────────────────────────────────────────────────┘  │
│                              ▼                                  │
│  ┌──────────────┐  ┌──────────────┐  ┌──────────────┐           │
│  │  Dashboard   │  │   Alerts     │  │   Metrics    │           │
│  │  • Job List  │  │  • Failures  │  │  • EPM       │           │
│  │  • History   │  │  • Timeouts  │  │  • Duration  │           │
│  └──────────────┘  └──────────────┘  └──────────────┘           │
└─────────────────────────────────────────────────────────────────┘
```

### When RabbitMQ Is Unreachable

The listener (Quartz.NET) and the filter (Hangfire) never wait for RabbitMQ. Each start and end of a job is serialized and put into a bounded in-memory buffer, and the job continues at once. A background publisher sends the buffered events in the order they were produced, with short timeouts (`ConnectTimeoutSeconds`, 3 by default), so an unreachable broker costs the background publisher a few seconds per attempt and never costs your jobs anything.

While the broker is down:

- Jobs run on schedule. Quartz.NET and Hangfire behave exactly as without the integration.
- Events that cannot be sent are moved to a local SQLite file, the durable outbox (`external_events_<WorkerId>.db` in `Worker:OfflineResilience:LocalStoragePath`, or in `Worker:ExternalScheduler:OutboxPath`). It survives a restart of your application.
- The publisher tries again every `RetryIntervalSeconds` (5). When the broker answers, it sends the outbox first, oldest first, then the new events. Milvaion receives every run, in order, and its history has no gap.
- If the buffer (`BufferCapacity`, 10,000 events) or the outbox (`MaxOutboxSize`, 100,000 events) is full, the oldest events are dropped and a warning with the count is logged (`External scheduler event buffer full: dropped N oldest events`). Nothing ever blocks a job.

Two automated tests check this on every build (`ExternalSchedulerBrokerOutageTests`): a Quartz.NET scheduler and a Hangfire server run jobs every 250 ms against a broker that accepts connections and never answers, as a stopped broker behind Docker's port forwarding does. All due runs start within 750 ms of their time; when the broker comes back, every start and end event arrives, each run's start before its end and runs in the order they started. With the integration packages up to 11.3.1, the same Quartz.NET test ran 1 of 16 due runs, and Hangfire's events arrived out of order.

Logs your job sends itself with `ILogPublisher.PublishLogAsync` are buffered too. `ILogPublisher.FlushAsync` does wait for the broker; do not call it at the end of a job if the job must not be delayed by an outage.

### Without a Broker

On an installation without RabbitMQ (`MilvaionConfig:Transport:Type=Postgres`), or when the scheduler's network may reach the API only over HTTPS, set `Worker:Transport:Type` to `Http` or `Grpc`, as for [gateway workers](37-worker-gateway.md). The registrations and run events then go to the API's worker gateway, and the worker registers and sends its heartbeat there.

```json
{
  "Worker": {
    "WorkerId": "quartz-worker",
    "Transport": { "Type": "Http" },
    "Http": { "BaseUrl": "https://milvaion.example.com", "ApiKey": "" }
  }
}
```

- The API key needs the `WorkerGateway.Connect` permission. Pass it as `Worker__Http__ApiKey`.
- On `Postgres`, new jobs go into the project of the API key. A job whose id belongs to a job of another project is refused, and so are run events of it. On `RabbitMQ`, as over the broker, new jobs go into the Default project.
- With `Grpc` the events go over HTTP to `Worker:Grpc:FallbackBaseUrl`, or to `Endpoint` when it is not set, so that address must also serve the HTTP gateway.
- Buffering, the durable outbox and the retries work as described above; an unreachable API counts as an unreachable broker. An event the gateway refuses as invalid (`400`) is logged and dropped, so it does not hold up the events behind it.
- Redis is not needed.

### Supported Schedulers

| Scheduler | SDK Package | Status |
|-----------|-------------|--------|
| **Quartz.NET** | `Milvasoft.Milvaion.Sdk.Worker.Quartz` | ✅ Available |
| **Hangfire** | `Milvasoft.Milvaion.Sdk.Worker.Hangfire` | ✅ Available |

---

## Dashboard Behavior for External Jobs

External jobs appear in the Milvaion dashboard with special indicators and restricted actions:

![Dashboard Overview](./src/externaljobs.png)

| Feature | Internal Jobs | External Jobs |
|---------|---------------|---------------|
| **Trigger Button** | ✅ Enabled | 🔒 Disabled |
| **Delete Button** | ✅ Enabled | 🔒 Disabled |
| **Edit Button** | ✅ Full edit | ⚠️ Limited edit |

### External Job Edit

When editing external jobs, the following fields are **disabled**:

| Field | Editable | Reason |
|-------|----------|--------|
| Display Name | ✅ Yes | Milvaion-only setting |
| Description | ✅ Yes | Milvaion-only setting |
| Tags | ✅ Yes | Milvaion-only setting |
| Zombie Timeout | ✅ Yes | Milvaion zombie detection |
| **Worker** | 🔒 No | Managed by Quartz |
| **Job Type** | 🔒 No | Managed by Quartz |
| **Schedule (Cron)** | 🔒 No | Managed by Quartz |
| **Job Data** | 🔒 No | Managed by Quartz |
| **Execution Timeout** | 🔒 No | Managed by Quartz |
| **Concurrent Policy** | 🔒 No | Managed by Quartz |
| **Active Status** | 🔒 No | Managed by Quartz |
| **Auto-Disable** | 🔒 No | Not applicable |

![Dashboard Overview](./src/externaljobdetail.png)

### Occurrence Detail View

External job occurrences show the external job ID:

```
EXTERNAL JOB: Samples.SendEmailJob
```

The **Cancel** button is disabled for external job occurrences since Milvaion cannot cancel jobs running in external job scheduler.


### Worker List

![Dashboard Overview](./src/externalworkerlist.png)

---

## Configuration Reference

### Worker Configuration

Same as milvaion worker except `ExternalScheduler` config;

| Property | Type | Required | Default | Description |
|----------|------|----------|---------|-------------|
| `WorkerId` | string | ✅ | - | Unique identifier for this worker |
| `MaxParallelJobs` | int | - | `10` | Maximum concurrent job executions |
| `RabbitMQ` | object | ✅ (Direct) | - | RabbitMQ connection settings. Not needed with `Transport:Type` `Http` or `Grpc` |
| `Redis` | object | ✅ (Direct) | - | Redis connection settings. Not needed with `Transport:Type` `Http` or `Grpc` |
| `Transport` | object | - | Direct | `Type`: `Http` or `Grpc` sends events through the [worker gateway](#without-a-broker) |
| `Heartbeat` | object | - | - | Heartbeat configuration |
| `ExternalScheduler` | object | - | - | External scheduler settings |

### ExternalScheduler Configuration

| Property | Type | Required | Default | Description |
|----------|------|----------|---------|-------------|
| `Source` | string | ✅ | - | Scheduler identifier (e.g., "Quartz", "Hangfire") |
| `BufferCapacity` | int | - | `10000` | Events held in memory while they wait to be sent. When full, the oldest are dropped and counted in a warning. |
| `ConnectTimeoutSeconds` | int | - | `3` | How long the background publisher waits for RabbitMQ to connect or confirm before it treats the broker as unreachable. |
| `RetryIntervalSeconds` | int | - | `5` | Pause between attempts while the broker is unreachable. |
| `DurableOutbox` | bool | - | `true` | Keep unsent events in a local SQLite file, so they survive a restart of the application. |
| `OutboxPath` | string | - | `Worker:OfflineResilience:LocalStoragePath` | Folder of the outbox file. Give it a volume in containers. |
| `MaxOutboxSize` | int | - | `100000` | Events kept in the outbox. When full, the oldest are dropped and counted in a warning. |

---

## Metrics and Monitoring

External jobs contribute to all Milvaion metrics:

| Metric | External Jobs Included |
|--------|------------------------|
| **Executions Per Minute (EPM)** | ✅ Yes |
| **Average Duration** | ✅ Yes |
| **Total Occurrences** | ✅ Yes |
| **Status Counters** (Running/Completed/Failed) | ✅ Yes |
| **Job Success Rate** | ✅ Yes |


## Quartz.NET Integration

### Quick Start

#### 1. Add NuGet Package

```bash
dotnet add package Milvasoft.Milvaion.Sdk.Worker.Quartz
```

#### 2. Configure Services

```csharp
using Milvasoft.Milvaion.Sdk.Worker.Quartz.Extensions;
using Quartz;

var builder = Host.CreateApplicationBuilder(args);

// Add Milvaion Quartz integration
// This registers core worker services AND Quartz listeners
builder.Services.AddMilvaionQuartzIntegration(builder.Configuration);

// Configure Quartz with your jobs
builder.Services.AddQuartz(q =>
{
    // Enable Milvaion listeners for job monitoring
    q.UseMilvaion();

    // Register your jobs
    var myJobKey = new JobKey("MyJob", "MyGroup");
    q.AddJob<MyJob>(opts => opts
        .WithIdentity(myJobKey)
        .WithDescription("My scheduled job"));

    q.AddTrigger(opts => opts
        .ForJob(myJobKey)
        .WithIdentity("MyJob-Trigger")
        .WithCronSchedule("0 0 * * * ?") // Every hour
        .WithDescription("Runs MyJob every hour"));
});

// Add Quartz hosted service
builder.Services.AddQuartzHostedService(q => q.WaitForJobsToComplete = true);

await builder.Build().RunAsync();
```

#### 3. Configure appsettings.json

```json
{
  "Worker": {
    "WorkerId": "quartz-worker",
    "MaxParallelJobs": 128,
    "RabbitMQ": {
      "Host": "rabbitmq",
      "Port": 5672,
      "Username": "guest",
      "Password": "guest",
      "VirtualHost": "/"
    },
    "Redis": {
      "ConnectionString": "redis:6379"
    },
    "Heartbeat": {
      "Enabled": true,
      "IntervalSeconds": 5
    },
    "ExternalScheduler": {
      "Source": "Quartz"
    }
  }
}
```

### Implementing Jobs with Milvaion Integration

Your Quartz jobs can publish logs to Milvaion for real-time monitoring:

```csharp
using Microsoft.Extensions.Logging;
using Milvasoft.Milvaion.Sdk.Worker.RabbitMQ;
using Quartz;

public class MyJob(ILogger<MyJob> logger, ILogPublisher logPublisher) : IJob
{
    public async Task Execute(IJobExecutionContext context)
    {
        var dataMap = context.MergedJobDataMap;
        
        // Get Milvaion tracking info (set by MilvaionJobListener)
        var correlationId = Guid.Parse(dataMap.GetString("Milvaion_CorrelationId") ?? Guid.Empty.ToString());
        var workerId = dataMap.GetString("Milvaion_WorkerId") ?? "quartz-worker";

        // Publish log to Milvaion
        await logPublisher.PublishLogAsync(correlationId, workerId, new OccurrenceLog
        {
            Level = LogLevel.Information.ToString(),
            Message = "Starting job execution...",
            Timestamp = DateTime.UtcNow
        });

        // Your job logic here
        await DoWorkAsync();

        // Publish completion log
        await logPublisher.PublishLogAsync(correlationId, workerId, new OccurrenceLog
        {
            Level = LogLevel.Information.ToString(),
            Message = "Job completed successfully",
            Timestamp = DateTime.UtcNow,
            Data = new Dictionary<string, object> { ["result"] = "success" }
        });

        // Flush logs before job completes
        await logPublisher.FlushAsync();
        
        // Set result (optional)
        context.Result = JsonSerializer.Serialize(new { Status = "Completed" });
    }
}
```


## Using the Pre-built Quartz Worker Docker Image

For quick testing deployments, use the pre-built Quartz worker image:

### Docker Run

```bash   
docker run -d \
  --name quartz-worker \
  -e Worker__RabbitMQ__Host=rabbitmq \
  -e Worker__RabbitMQ__Port=5672 \
  -e Worker__RabbitMQ__Username=guest \
  -e Worker__RabbitMQ__Password=guest \
  -e Worker__Redis__ConnectionString=redis:6379 \
  milvasoft/milvaion-sample-quartz-worker:latest
```

### Docker Compose

```yaml
services:
  quartz-worker:
    image: milvasoft/milvaion-sample-quartz-worker:latest
    container_name: quartz-worker
    restart: unless-stopped
    environment:
      - Worker__WorkerId=quartz-worker-1
      - Worker__RabbitMQ__Host=rabbitmq
      - Worker__RabbitMQ__Port=5672
      - Worker__RabbitMQ__Username=guest
      - Worker__RabbitMQ__Password=guest
      - Worker__Redis__ConnectionString=redis:6379
      - Worker__ExternalScheduler__Source=Quartz
    networks:
      - milvaion-network
    depends_on:
      - rabbitmq
      - redis

  # Add more workers for scaling
  quartz-worker-2:
    image: milvasoft/milvaion-sample-quartz-worker:latest
    container_name: quartz-worker-2
    restart: unless-stopped
    environment:
      - Worker__WorkerId=quartz-worker-2
      - Worker__RabbitMQ__Host=rabbitmq
      # ... same config
```

### Kubernetes Deployment

```yaml
apiVersion: apps/v1
kind: Deployment
metadata:
  name: quartz-worker
spec:
  replicas: 3
  selector:
    matchLabels:
      app: quartz-worker
  template:
    metadata:
      labels:
        app: quartz-worker
    spec:
      containers:
        - name: quartz-worker
          image: milvasoft/milvaion-quartz-worker:latest
          env:
            - name: Worker__WorkerId
              valueFrom:
                fieldRef:
                  fieldPath: metadata.name
            - name: Worker__RabbitMQ__Host
              valueFrom:
                configMapKeyRef:
                  name: milvaion-config
                  key: rabbitmq-host
            - name: Worker__RabbitMQ__Username
              valueFrom:
                secretKeyRef:
                  name: rabbitmq-credentials
                  key: username
            - name: Worker__RabbitMQ__Password
              valueFrom:
                secretKeyRef:
                  name: rabbitmq-credentials
                  key: password
            - name: Worker__Redis__ConnectionString
              valueFrom:
                configMapKeyRef:
                  name: milvaion-config
                  key: redis-connection
          resources:
            requests:
              memory: "256Mi"
              cpu: "250m"
            limits:
              memory: "512Mi"
              cpu: "500m"
```


## How Quartz Jobs Are Tracked

### Job Registration

When Quartz starts, `MilvaionSchedulerListener` registers all jobs:

```
Quartz → ExternalJobRegistrationMessage → RabbitMQ → ExternalJobTrackerService
                                                              ↓
                                                    Creates ScheduledJob
                                                    (IsExternal = true)
```

### Job Execution

When a job runs, `MilvaionJobListener` tracks the execution:

```
JobToBeExecuted:
Quartz → ExternalJobOccurrenceMessage (Starting) → RabbitMQ → ExternalJobTrackerService
                                                                      ↓
                                                            Creates JobOccurrence
                                                            (Status = Running)

JobWasExecuted:
Quartz → ExternalJobOccurrenceMessage (Completed/Failed) → RabbitMQ → ExternalJobTrackerService
                                                                              ↓
                                                                    Updates JobOccurrence
                                                                    (Status, Duration, Result)
```

### Logs

Jobs can publish logs via `ILogPublisher`:

```
Job → ILogPublisher.PublishLogAsync → RabbitMQ → LogCollectorService
                                                   ↓
                                         Adds to JobOccurrence.Logs
                                         Publishes via SignalR
```

---

## Hangfire Integration

### Quick Start

#### 1. Add NuGet Package

```bash
dotnet add package Milvasoft.Milvaion.Sdk.Worker.Hangfire
```

#### 2. Configure Services

```csharp
using Hangfire;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Milvasoft.Milvaion.Sdk.Worker.Hangfire.Extensions;

var builder = Host.CreateApplicationBuilder(args);

// Add Milvaion Hangfire integration
// This registers core worker services AND Hangfire filters
builder.Services.AddMilvaionHangfireIntegration(builder.Configuration);

// Register your job classes
builder.Services.AddTransient<MyEmailJob>();
builder.Services.AddTransient<MyReportJob>();

// Configure Hangfire with your storage
builder.Services.AddHangfire((sp, config) =>
{
    // Use your preferred storage (PostgreSQL, SQL Server, Redis, etc.)
    config.UsePostgreSqlStorage(connectionString);
    // Or for testing: config.UseInMemoryStorage();
    
    // Enable Milvaion filter for job monitoring
    config.UseMilvaion(sp);
});

// Add Hangfire server
builder.Services.AddHangfireServer(options =>
{
    options.WorkerCount = 4;
    options.Queues = ["default", "critical"];
});

var host = builder.Build();

// Configure recurring jobs after host is built
using (var scope = host.Services.CreateScope())
{
    var recurringJobManager = scope.ServiceProvider.GetRequiredService<IRecurringJobManager>();

    // Register recurring jobs
    recurringJobManager.AddOrUpdate<MyEmailJob>(
        "daily-email-job",
        job => job.SendDailyDigest(CancellationToken.None),
        Cron.Daily);

    recurringJobManager.AddOrUpdate<MyReportJob>(
        "hourly-report-job",
        job => job.GenerateReport("sales", CancellationToken.None),
        Cron.Hourly);
}

return await host.RunMilvaionWorkerAsync();
```

#### 3. Configure appsettings.json

```json
{
  "Worker": {
    "WorkerId": "hangfire-worker",
    "MaxParallelJobs": 128,
    "RabbitMQ": {
      "Host": "rabbitmq",
      "Port": 5672,
      "Username": "guest",
      "Password": "guest",
      "VirtualHost": "/"
    },
    "Redis": {
      "ConnectionString": "redis:6379"
    },
    "Heartbeat": {
      "Enabled": true,
      "IntervalSeconds": 5
    },
    "ExternalScheduler": {
      "Source": "Hangfire"
    }
  }
}
```

### Implementing Jobs

Hangfire jobs are simple classes with methods:

```csharp
using Microsoft.Extensions.Logging;

public class MyEmailJob(ILogger<MyEmailJob> logger)
{
    private readonly ILogger<MyEmailJob> _logger = logger;

    public async Task SendDailyDigest(CancellationToken cancellationToken)
    {
        _logger.LogInformation("📧 Starting daily email digest...");

        // Your job logic here
        var recipients = await GetRecipientsAsync();
        
        foreach (var recipient in recipients)
        {
            _logger.LogInformation("Sending email to {Recipient}", recipient);
            await SendEmailAsync(recipient, cancellationToken);
        }

        _logger.LogInformation("✅ Daily email digest completed!");
    }
}

public class MyReportJob(ILogger<MyReportJob> logger)
{
    private readonly ILogger<MyReportJob> _logger = logger;

    public async Task GenerateReport(string reportType, CancellationToken cancellationToken)
    {
        _logger.LogInformation("📊 Generating {ReportType} report...", reportType);

        // Simulate report generation
        for (int progress = 0; progress <= 100; progress += 20)
        {
            _logger.LogInformation("Report progress: {Progress}%", progress);
            await Task.Delay(1000, cancellationToken);
        }

        _logger.LogInformation("✅ Report generated successfully!");
    }
}
```

### How Hangfire Jobs Are Tracked

#### Job Registration

When a Hangfire job is created, `MilvaionJobFilter.OnCreating()` registers it:

```
Hangfire → OnCreating() ? ExternalJobRegistry
                              ↓
                    Stores job config locally
                              ↓
HangfireWorkerStartupService ? WorkerListenerPublisher ? RabbitMQ ? Milvaion Server
                                                                         ↓
                                                               Creates ScheduledJob
                                                               (IsExternal = true)
```

#### Job Execution

When a job runs, `MilvaionJobFilter` tracks the execution:

```
OnPerforming():
Hangfire → MilvaionJobFilter → ExternalJobOccurrenceMessage (Starting) → RabbitMQ
                 ↓                                                          ↓
    • Generate CorrelationId                                    ExternalJobTrackerService
    • Store in JobParameters                                             ↓
                                                               Creates JobOccurrence
                                                               (Status = Running)

OnPerformed():
Hangfire → MilvaionJobFilter → ExternalJobOccurrenceMessage (Completed/Failed) → RabbitMQ
                 ↓                                                                    ↓
    • Get CorrelationId from JobParameters                           ExternalJobTrackerService
    • Calculate duration from StartTime                                       ↓
    • Capture exception if failed                              Updates JobOccurrence
                                                               (Status, Duration, Result, Exception)
```

#### Job Cancellation

When a job is deleted/cancelled, `MilvaionJobFilter.OnStateElection()` handles it:

```
OnStateElection(DeletedState):
Hangfire → MilvaionJobFilter → ExternalJobOccurrenceMessage (Cancelled) → RabbitMQ
                                                                              →
                                                               ExternalJobTrackerService
                                                                              →
                                                               Updates JobOccurrence
                                                               (Status = Cancelled)
```
---

## Using the Pre-built Hangfire Worker Docker Image

For quick testing deployments, use the pre-built Hangfire worker image:

### Docker Run

```bash
docker run -d \
  --name hangfire-worker \
  -e Worker__RabbitMQ__Host=rabbitmq \
  -e Worker__RabbitMQ__Port=5672 \
  -e Worker__RabbitMQ__Username=guest \
  -e Worker__RabbitMQ__Password=guest \
  -e Worker__Redis__ConnectionString=redis:6379 \
  milvasoft/milvaion-sample-hangfire-worker:latest
```

### Docker Compose

```yaml
services:
  hangfire-worker:
    image: milvasoft/milvaion-sample-hangfire-worker:latest
    container_name: hangfire-worker
    restart: unless-stopped
    environment:
      - Worker__WorkerId=hangfire-worker-1
      - Worker__RabbitMQ__Host=rabbitmq
      - Worker__RabbitMQ__Port=5672
      - Worker__RabbitMQ__Username=guest
      - Worker__RabbitMQ__Password=guest
      - Worker__Redis__ConnectionString=redis:6379
      - Worker__ExternalScheduler__Source=Hangfire
    networks:
      - milvaion-network
    depends_on:
      - rabbitmq
      - redis
```

---

## Troubleshooting

### Jobs Not Appearing in Dashboard

1. **Check RabbitMQ Connection**
   ```bash
   docker logs quartz-worker | grep -i "connected to rabbitmq"
   ```

2. **Check ExternalJobTrackerService**
   ```bash
   docker logs milvaion-api | grep -i "external"
   ```

3. **Verify Configuration**
   - Ensure `ExternalScheduler.Source` is set
   - Check RabbitMQ credentials

### Occurrences Not Updating

1. **Check Correlation ID**
   - Ensure `Milvaion_CorrelationId` is in JobDataMap

2. **Check Listener Registration**
   - Verify `q.UseMilvaion()` is called

### Logs Not Appearing

1. **Check LogPublisher**
   - Ensure `ILogPublisher` is injected
   - Call `FlushAsync()` before job completes

2. **Check CorrelationId**
   - Logs require valid `CorrelationId`
