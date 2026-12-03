using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Milvasoft.Milvaion.Sdk.Worker;

var builder = Host.CreateApplicationBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(o =>
{
    o.SingleLine = true;
    o.TimestampFormat = "HH:mm:ss.fff ";
});

builder.Services.AddMilvaionWorkerWithJobs(builder.Configuration);

var host = builder.Build();

// The suite waits for this line before it treats the worker as started.
Console.WriteLine($"CHAOS-WORKER-PID {Environment.ProcessId}");

return await host.RunMilvaionWorkerAsync();
