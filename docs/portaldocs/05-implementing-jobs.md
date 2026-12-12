---
id: implementing-jobs
title: Implementing Jobs
sidebar_position: 5
description: Advanced job patterns including async jobs, DI, retries, and error handling.
---


# Implementing Jobs

This guide covers advanced job implementation patterns including dependency injection, error handling, long-running jobs, and testing.

## Job Interfaces

Milvaion provides four interfaces:

| Interface                 | Async | Returns Result | Use Case                                   |
|---------------------------|-------|----------------|--------------------------------------------|
| `IJob`                    | No    | No             | Simple synchronous operations (legacy)     |
| `IJobWithResult<TResult>` | No   | Yes            | Sync operations that return data            |
| `IAsyncJob`               | Yes   | No             | **Recommended** for most jobs               |
| `IAsyncJobWithResult<TResult>` | Yes | Yes         | Async operations that return data           |


> **Best Practice**: Always use async interfaces (`IAsyncJob` or `IAsyncJobWithResult`). Synchronous jobs block threads and don't support cancellation properly.

## Basic Job Structure

```csharp
using System.Text.Json;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;

namespace MyWorker.Jobs;

public class ProcessOrderJob : IAsyncJob
{
    public async Task ExecuteAsync(IJobContext context)
    {
        // 1. Log start
        context.LogInformation("?? Processing order...");
        
        // 2. Parse job data
        var data = ParseJobData<OrderJobData>(context);
        
        // 3. Validate
        ValidateData(data, context);
        
        // 4. Execute business logic
        await ProcessOrderAsync(data, context.CancellationToken);
        
        // 5. Log completion
        context.LogInformation("? Order processed successfully");
    }
    
    private T ParseJobData<T>(IJobContext context) where T : new()
    {
        if (string.IsNullOrWhiteSpace(context.Job.JobData))
            return new T();
            
        return JsonSerializer.Deserialize<T>(context.Job.JobData) ?? new T();
    }
    
    private void ValidateData(OrderJobData data, IJobContext context)
    {
        if (data.OrderId <= 0)
        {
            context.LogError("Invalid OrderId");
            throw new ArgumentException("OrderId must be positive");
        }
    }
    
    private async Task ProcessOrderAsync(OrderJobData data, CancellationToken ct)
    {
        // Your business logic here
        await Task.Delay(1000, ct);
    }
}

public class OrderJobData
{
    public int OrderId { get; set; }
    public string CustomerId { get; set; } = "";
}
```

### Reading Typed Job Data

`IJobContext` reads the job data for you. Property names match in any case, and enum values can be given by name (`"High"`, as the job form lists them) or by number, with or without `[JsonConverter]` on the enum. A `string` property takes any JSON value: an object, array, number or `true` arrives as its JSON text. A workflow step that fills a text field with `{{ steps.read.result.rows }}` (the content of an input file, say) therefore gets the rows as JSON instead of failing the job.

| Call | No job data | Data that cannot be read |
|------|-------------|--------------------------|
| `context.GetRequiredData<T>()` | Fails the job without retries | Fails the job without retries, with the reason as its error |
| `context.GetDataOrNew<T>()` | Returns `new T()` | Fails the job without retries, with the reason as its error |
| `context.GetData<T>()` | Returns `null` | Returns `null` and writes the reason to the occurrence log as a warning |

The reason names the property and the problem, for example: `The job data could not be read as ScriptJobData: The JSON value could not be converted to System.Collections.Generic.List`1[System.String]. Path: $.Arguments`. Use `GetRequiredData<T>()` for data the job cannot run without; the built-in workers do. A job that has sensible defaults uses `GetDataOrNew<T>()`, so a typo in the data does not quietly run the job on its defaults.

```csharp
public async Task ExecuteAsync(IJobContext context)
{
    var data = context.GetRequiredData<OrderJobData>();

    await ProcessOrderAsync(data, context.CancellationToken);
}
```

## Dependency Injection

### Injecting Services

Jobs fully support constructor injection:

```csharp
public class SendEmailJob : IAsyncJob
{
    private readonly IEmailService _emailService;
    private readonly IUserRepository _userRepository;
    private readonly ILogger<SendEmailJob> _logger;
    
    public SendEmailJob(
        IEmailService emailService,
        IUserRepository userRepository,
        ILogger<SendEmailJob> logger)
    {
        _emailService = emailService;
        _userRepository = userRepository;
        _logger = logger;
    }
    
    public async Task ExecuteAsync(IJobContext context)
    {
        var data = JsonSerializer.Deserialize<EmailJobData>(context.Job.JobData ?? "{}");
        
        // Use injected services
        var user = await _userRepository.GetByIdAsync(data.UserId);
        
        await _emailService.SendAsync(
            to: user.Email,
            subject: data.Subject,
            body: data.Body
        );
        
        // Both logger and context.LogInformation work
        _logger.LogInformation("Email sent to {Email}", user.Email);
        context.LogInformation($"Email sent to {user.Email}");
    }
}
```

### Registering Services

In `Program.cs`:

```csharp
var builder = Host.CreateApplicationBuilder(args);

// Register your services
builder.Services.AddScoped<IEmailService, SmtpEmailService>();
builder.Services.AddScoped<IUserRepository, UserRepository>();

// Register HttpClient with retry policies
builder.Services.AddHttpClient<IExternalApiClient, ExternalApiClient>()
    .AddTransientHttpErrorPolicy(p => 
        p.WaitAndRetryAsync(3, retry => TimeSpan.FromSeconds(Math.Pow(2, retry))));

// Register database context
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Default")));

// Register Worker SDK (must be last)
builder.Services.AddMilvaionWorkerWithJobs(builder.Configuration);

var host = builder.Build();
return await host.RunMilvaionWorkerAsync();
```

### Scoped vs Singleton Services

Jobs are created per-execution (scoped), so:

- ✅ **Scoped services**: Fully supported (DbContext, repositories)
- ✅ **Transient services**: Fully supported
- ⚠️ **Singleton services**: Supported, but must be thread-safe

```csharp
// Correct - scoped lifetime per job execution
builder.Services.AddScoped<IOrderProcessor, OrderProcessor>();

// ⚠️ Be careful - shared across all job executions
builder.Services.AddSingleton<ICache, MemoryCache>();

```

## Handling Cancellation

### Why Cancellation Matters

Workers receive cancellation requests when:

- User cancels a job from the dashboard
- Worker is shutting down (SIGTERM)
- Execution timeout is exceeded

### Checking Cancellation

```csharp
public async Task ExecuteAsync(IJobContext context)
{
    var items = await FetchItemsAsync();
    
    foreach (var item in items)
    {
        // Option 1: Throw if cancelled
        context.CancellationToken.ThrowIfCancellationRequested();
        
        // Option 2: Check and exit gracefully
        if (context.CancellationToken.IsCancellationRequested)
        {
            context.LogWarning("Cancellation requested, stopping gracefully");
            return;
        }
        
        await ProcessItemAsync(item, context.CancellationToken);
    }
}
```

### Passing CancellationToken

Always pass the token to async operations:

```csharp
public async Task ExecuteAsync(IJobContext context)
{
    var ct = context.CancellationToken;
    
    // Pass to HTTP calls
    var response = await _httpClient.GetAsync(url, ct);
    
    // Pass to database queries
    var users = await _dbContext.Users.ToListAsync(ct);
    
    // Pass to delays
    await Task.Delay(1000, ct);
    
    // Pass to your services
    await _myService.ProcessAsync(data, ct);
}
```

## Error Handling

### Transient vs Permanent Errors

| Error Type     | Should Retry | Examples                                   |
|----------------|-------------|--------------------------------------------|
| **Transient**  | Yes         | Network timeout, rate limit, DB connection |
| **Permanent**  | No          | Invalid data, auth failure, business rules |


### Custom Exception Types

You can distinguish between permanent and transient exceptions to decide whether a job should be retried.

Throw a sdk defined PermanentJobException to disable retry behavior for the job.

```csharp

public class PermanentJobException : Exception
{
    public PermanentJobException(string message, Exception inner = null)  : base(message, inner) { }
}

```

```csharp
// In your job
public async Task ExecuteAsync(IJobContext context)
{
    try
    {
        await _externalApi.CallAsync();
    }
    catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.ServiceUnavailable)
    {
        // re-throw for retry
        throw;
    }
    catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.BadRequest)
    {
        // Permanent error - execution will not retry 
        throw new PermanentJobException("Service unavailable!", ex);
    }
}
```

### Retry at a Specific Time

When a job can't run now but you know when it can (an API quota that resets at 11:00 UTC, say), throw `RetryAfterException` with that time instead of letting it retry with backoff:

```csharp
catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
{
    throw new RetryAfterException(DateTime.UtcNow.Date.AddHours(11), "YouTube upload quota used up", ex);
}
```

The worker doesn't retry the job and doesn't send it to the dead letter queue; it reports the occurrence as Failed together with the time. In a workflow step Milvaion reruns the step at that time, without using up the workflow's Max Step Retries (see [Workflows — Retry at a Specific Time](20-workflows.md#retry-at-a-specific-time)). In a standalone job the occurrence simply ends as Failed.

## Returning Results

Use `IAsyncJobWithResult<TResult>` to return data:

```csharp
public class GenerateReportJob : IAsyncJobWithResult<string>
{
    private readonly IReportService _reportService;
    
    public GenerateReportJob(IReportService reportService)
    {
        _reportService = reportService;
    }
    
    public async Task<string> ExecuteAsync(IJobContext context)
    {
        var data = JsonSerializer.Deserialize<ReportJobData>(context.Job.JobData ?? "{}");
        
        context.LogInformation($"Generating {data.ReportType} report...");
        
        var report = await _reportService.GenerateAsync(
            data.ReportType,
            data.StartDate,
            data.EndDate,
            context.CancellationToken
        );
        
        context.LogInformation($"Report generated: {report.FileName}");
        
        // Return JSON - stored in occurrence.Result
        return JsonSerializer.Serialize(new
        {
            ReportId = report.Id,
            FileName = report.FileName,
            RowCount = report.RowCount,
            FileSize = report.FileSize
        });
    }
}
```

The result is stored in the occurrence and visible in the dashboard.

## Long-Running Jobs

### Configuration

For jobs that run for hours, configure appropriate timeouts:

```json
{
  "JobConsumers": {
    "DataMigrationJob": {
      "ExecutionTimeoutSeconds": 14400,
      "MaxRetries": 1,
      "BaseRetryDelaySeconds": 60
    }
  }
}
```

> **Note**: 14400 seconds = 4 hours

### Progress Logging

Keep users informed with periodic logs:

```csharp
public async Task ExecuteAsync(IJobContext context)
{
    var items = await LoadItemsAsync();
    var total = items.Count;
    var processed = 0;
    
    context.LogInformation($"Starting migration of {total} items");
    
    foreach (var item in items)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        
        await ProcessItemAsync(item);
        processed++;
        
        // Log progress every 100 items or 10%
        if (processed % 100 == 0 || processed % (total / 10) == 0)
        {
            var percent = (processed * 100) / total;
            context.LogInformation($"Progress: {processed}/{total} ({percent}%)");
        }
    }
    
    context.LogInformation("Migration complete: {Count} items processed", processed);
}
```

### Heartbeat Considerations

Long-running jobs need RabbitMQ heartbeats. The SDK handles this automatically with:

- `ConsumerDispatchConcurrency` set appropriately
- Async job execution (doesn't block heartbeat thread)

## Logging Best Practices

### Log Levels

```csharp
public async Task ExecuteAsync(IJobContext context)
{
    // Information - Normal flow, key milestones
    context.LogInformation("Starting email send...");
    
    // Warning - Unexpected but handled situations
    context.LogWarning("Rate limited, backing off...");
    
    // Error - Failures (usually with exception)
    context.LogError("Failed to send email", exception);
    
    // Debug - Detailed info for troubleshooting (not shown by default)
    context.Log(LogLevel.Debug, $"Email payload: {jsonPayload}");
}
```

### Structured Data

Pass additional data for filtering/analysis:

```csharp
context.LogInformation("Order processed", new Dictionary<string, object>
{
    ["OrderId"] = data.OrderId,
    ["CustomerId"] = data.CustomerId,
    ["TotalAmount"] = data.TotalAmount,
    ["ItemCount"] = data.Items.Count
});
```

### Avoid Sensitive Data

```csharp
// ❌ Do not log sensitive data
context.LogInformation($"Processing payment with card {cardNumber}");

// Mask or omit sensitive data
context.LogInformation($"Processing payment for order {orderId}");
context.LogInformation($"Card ending in {cardNumber[^4..]}");

```

## Testing Jobs

### Unit Testing

```csharp
public class SendEmailJobTests
{
    [Fact]
    public async Task ExecuteAsync_SendsEmail_WhenDataIsValid()
    {
        // Arrange
        var emailService = new Mock<IEmailService>();
        var job = new SendEmailJob(emailService.Object);
        
        var context = new MockJobContext
        {
            Job = new ScheduledJob
            {
                JobData = JsonSerializer.Serialize(new EmailJobData
                {
                    To = "test@example.com",
                    Subject = "Test",
                    Body = "Hello"
                })
            }
        };
        
        // Act
        await job.ExecuteAsync(context);
        
        // Assert
        emailService.Verify(x => x.SendAsync(
            "test@example.com",
            "Test",
            "Hello",
            It.IsAny<CancellationToken>()
        ), Times.Once);
    }
    
    [Fact]
    public async Task ExecuteAsync_ThrowsArgumentException_WhenToIsEmpty()
    {
        // Arrange
        var emailService = new Mock<IEmailService>();
        var job = new SendEmailJob(emailService.Object);
        
        var context = new MockJobContext
        {
            Job = new ScheduledJob { JobData = "{}" }
        };
        
        // Act & Assert
        await Assert.ThrowsAsync<ArgumentException>(
            () => job.ExecuteAsync(context)
        );
    }
}
```

### MockJobContext

Create a test helper:

```csharp
public class MockJobContext : IJobContext
{
    public Guid OccurrenceId { get; set; } = Guid.CreateVersion7();
    public ScheduledJob Job { get; set; } = new();
    public string WorkerId { get; set; } = "test-worker";
    public CancellationToken CancellationToken { get; set; } = CancellationToken.None;
    
    public List<string> Logs { get; } = new();
    
    public void LogInformation(string message, Dictionary<string, object> data = null)
        => Logs.Add($"[INFO] {message}");
        
    public void LogWarning(string message, Dictionary<string, object> data = null)
        => Logs.Add($"[WARN] {message}");
        
    public void LogError(string message, Exception ex = null, Dictionary<string, object> data = null)
        => Logs.Add($"[ERROR] {message}");
}
```

## What's Next?

- **[Configuration](06-configuration.md)** - All configuration options
- **[Deployment](07-deployment.md)** - Production deployment
- **[Reliability](08-reliability.md)** - Retry, DLQ, and error handling
