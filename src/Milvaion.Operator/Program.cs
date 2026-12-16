using k8s;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Operator;
using Milvaion.Operator.Appliers;
using Milvaion.Operator.Kubernetes;
using Milvaion.Operator.Reconciliation;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddOptions<OperatorOptions>()
       .Bind(builder.Configuration.GetSection(OperatorOptions.Section))
       .Validate(o => Uri.TryCreate(o.MilvaionUrl, UriKind.Absolute, out _), "Operator:MilvaionUrl must be the absolute address of the Milvaion API.")
       .Validate(o => !string.IsNullOrWhiteSpace(o.ApiKey), "Operator:ApiKey is required.")
       .ValidateOnStart();

builder.Services.AddSingleton<IKubernetes>(_ => new Kubernetes(KubernetesClientConfiguration.IsInCluster()
                                                                    ? KubernetesClientConfiguration.InClusterConfig()
                                                                    : KubernetesClientConfiguration.BuildConfigFromConfigFile()));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IProcessRunner, ProcessRunner>();
builder.Services.AddSingleton<CliApplier>();
builder.Services.AddHttpClient<MilvaionApiClient>(c => c.Timeout = TimeSpan.FromSeconds(60));
builder.Services.AddSingleton<CalendarApplier>(sp => new CalendarApplier(sp.GetRequiredService<MilvaionApiClient>()));
builder.Services.AddSingleton<IApplierRouter, ApplierRouter>();
builder.Services.AddSingleton<IResourceStore, KubernetesResourceStore>();
builder.Services.AddSingleton(sp => new Reconciler(sp.GetRequiredService<IResourceStore>(),
                                                   sp.GetRequiredService<IApplierRouter>(),
                                                   sp.GetRequiredService<TimeProvider>(),
                                                   TimeSpan.FromMinutes(Math.Max(sp.GetRequiredService<IOptions<OperatorOptions>>().Value.ReapplyMinutes, 1)),
                                                   sp.GetRequiredService<ILogger<Reconciler>>()));
builder.Services.AddSingleton<WorkQueue>();
builder.Services.AddHostedService<ResourceWatcher>();
builder.Services.AddHostedService<ReconcileLoop>();

await builder.Build().RunAsync();
