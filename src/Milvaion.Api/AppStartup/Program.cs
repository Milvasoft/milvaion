using Milvaion.Application.Features.Workflows.WorkflowTriggers;
using Microsoft.Extensions.Options;
using Milvaion.Api;
using Milvaion.Api.AppStartup;
using Milvaion.Api.Grpc;
using Milvaion.Api.Hubs;
using Milvaion.Api.Middlewares;
using Microsoft.AspNetCore.Authentication;
using Milvaion.Api.Migrations;
using Milvaion.Api.Services.Projects;
using Milvaion.Api.Services.Apps;
using Milvaion.Api.Services.Webhooks;
using Milvaion.Application;
using Milvaion.Application.Utils.LinkedWithFormatters;
using Milvaion.Infrastructure;
using Milvaion.Application.Interfaces.Messaging;
using Milvasoft.Components.Rest;
using Milvasoft.Core.Utils.Converters;
using Serilog;
using System.Reflection;

// Print the version and stop, without building the host: running this inside a live container must not start a
// second instance that migrates, schedules or consumes next to the real one.
if (args.Any(a => a is "--version" or "-v"))
{
    Console.WriteLine(Milvaion.Application.Utils.MilvaionVersion.Current);
    return;
}

try
{
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
        WebRootPath = GlobalConstant.WWWRoot
    });

    // Milvasoft 12 only lets clients filter, sort and look up properties marked [Filterable(true)] unless this is
    // false. Milvaion's lists filter and sort by plain entity properties, so keep them usable; sensitive properties
    // (password/secret names, encrypted or masked ones) are still refused by the library.
    Milvasoft.Components.Rest.Request.RequestQueryOptions.RequireExplicitOptIn = false;

    if (builder.Environment.IsDevelopment())
        MissingResxKeyFinder.FindAndPrintToConsole();

    // Must run before anything reads the identity options or MilvaionConfig. Never refuses to start: a missing
    // secret is replaced with a process-local random value and reported once the logger exists.
    var generatedSecrets = builder.Configuration.EnsureSigningSecrets();

    var assemblies = new Assembly[] { ApplicationAssembly.Assembly, InfrastructureAssembly.Assembly, DomainAssembly.Assembly, PresentationAssembly.Assembly };

    builder.AddObservibilityAndLogging();

    #region ConfigureServices

    // Add services to the container.
    var services = builder.Services;

    var config = builder.Configuration.GetSection(nameof(MilvaionConfig)).Get<MilvaionConfig>();

    services.AddSingleton(config);

    services.AddControllers()
            .AddApplicationPart(PresentationAssembly.Assembly)
            .ConfigureApplicationPartManager(manager => manager.FeatureProviders.Add(new DeveloperEndpointsFeatureProvider(builder.Configuration.IsDeveloperEndpointsEnabled())));

    services.AddEndpointsApiExplorer();

    services.AddVersioning();

    services.AddOpenApi(assemblies);

    services.AddAuthorization(builder.Configuration);

    services.AddMilvaionMcp();

    services.AddHttpContextAccessor();

    // Resolves the project of every request and the caller's permissions in it. See docs/githubdocs/PROJECTS-DESIGN.md.
    services.AddSingleton<ProjectRequestResolver>();
    services.AddTransient<IClaimsTransformation, ProjectClaimsTransformation>();

    services.AddMultiLanguageSupport(builder.Configuration);

    services.ConfigureCurrentMilvaJsonSerializerOptions().AddResponseConverters();

    services.AddAndConfigureResponseCompression();

    services.AddApplicationServices(assemblies);

    services.AddHostedService<MigrationHostedService>();

    services.AddInfrastructureServices(builder.Configuration);

    // Add SignalR
    services.AddSignalR();
    services.AddSingleton<Milvaion.Api.Services.HubConnectionMonitor>();
    services.AddHostedService(sp => sp.GetRequiredService<Milvaion.Api.Services.HubConnectionMonitor>());

    // Register SignalR event publisher
    services.AddScoped<Milvaion.Application.Interfaces.IJobOccurrenceEventPublisher, Milvaion.Api.Services.SignalRJobOccurrenceEventPublisher>();

    services.AddLinkedWithFormatters(assemblies);

    services.AddFetchers();

    #endregion

    services.AddCorsFromConfiguration(builder.Configuration);

    services.AddForwardedHeadersFromConfiguration(builder.Configuration);

    services.AddLoginRateLimiter(builder.Configuration);

    services.AddWebhooks(builder.Configuration);

    // Optional gRPC worker gateway (WorkerGateway:Grpc:Enabled). See docs/portaldocs/46-worker-transports.md.
    services.AddWorkerGatewayGrpc(builder.Configuration);

    services.Configure<RouteOptions>(options =>
    {
        options.LowercaseUrls = true;
        options.LowercaseQueryStrings = true;
    });

    // Configure the HTTP request pipeline.
    var app = builder.Build();

    foreach (var generatedSecret in generatedSecrets)
        app.Logger.LogWarning("{SecretPath} is not configured. A random value was generated for this process only: restarts invalidate everything signed with it and replicas will not agree. Set it through the environment.", generatedSecret);

    // Before the path base and routing, so every later component sees the client address and scheme.
    app.UseForwardedHeadersFromConfiguration(builder.Configuration);

    // PathBase support: when BasePath is configured (e.g. "/milvaion"), all middleware and endpoints (controllers, hubs, static files, SPA fallback) are automatically scoped to it.
    // UseRouting() MUST be called explicitly right after UsePathBase so that route matching happens on the already-stripped path, not the full original path.
    if (!string.IsNullOrWhiteSpace(config?.BasePath))
    {
        app.UsePathBase(config.BasePath);
        app.UseRouting();
    }

    var effectiveBasePath = string.IsNullOrWhiteSpace(config?.BasePath) ? "/" : config.BasePath;
    var publicBasePath = config?.EffectivePublicBasePath;

    if (app.Logger.IsEnabled(LogLevel.Information))
        app.Logger.LogInformation("Milvaion starting on base path: {BasePath} (public: {PublicBasePath})",
                                  effectiveBasePath,
                                  string.IsNullOrWhiteSpace(publicBasePath) ? "/" : publicBasePath);

    app.UseCorsFromConfiguration(builder.Configuration);

    // SPA assets are built with a placeholder in place of the base path and substituted here, so one image can
    // be served under any prefix. The public value is the one the browser resolves against - behind a
    // prefix-stripping proxy that is not the same as the path base this application listens on.
    // See RuntimeBasePathAssets.
    // Off when the dashboard is hosted by its own container (milvaion-ui): the API then serves only its routes.
    var serveUi = config?.Ui?.Enabled != false;

    var spaAssets = serveUi ? app.LoadRuntimeBasePathAssets(publicBasePath) : null;

    if (!serveUi)
        app.Logger.LogInformation("The dashboard is not served by this process (MilvaionConfig:Ui:Enabled=false).");

    #region Configure

    // This must be first - BEFORE static files
    app.UseResponseCompression();

    // Headers that keep the panel out of frames and stop content sniffing (MLV-API-08). Opt out with
    // MilvaionConfig:SecurityHeaders:Enabled=false, for example to embed the panel in another site.
    app.UseSecurityHeaders(builder.Configuration);

    // Prometheus metrics endpoint - /api/metrics
    app.UsePrometheusMetrics(builder.Configuration);

    // Must come before UseStaticFiles, which would otherwise serve the un-substituted file from disk.
    if (serveUi)
        app.UseRuntimeBasePath(spaAssets);

    // Serve static files (wwwroot)
    if (serveUi)
        StaticFileExtensions.UseStaticFiles(app, new StaticFileOptions
        {
            OnPrepareResponse = ctx =>
            {
                var name = ctx.File.Name;

                // The service worker, its registration script, the manifest and the shell decide which release the
                // browser runs. Without a header a CDN (Cloudflare) applied its own TTL to sw.js and kept every user on
                // the previous dashboard for hours after a deployment.
                if (name is "sw.js" or "registerSW.js" or "manifest.webmanifest" or "index.html")
                    ctx.Context.Response.Headers.CacheControl = "no-cache, max-age=0, must-revalidate";
                // Cache static assets for 1 year (immutable hashed filenames)
                else if (name.Contains('-') && (name.EndsWith(".js") || name.EndsWith(".css")))
                    ctx.Context.Response.Headers.CacheControl = "public,max-age=31536000,immutable";
            }
        });

    app.UseRequestLocalization();

    app.UseMiddleware<ExceptionMiddleware>();

    app.UseRateLimiter();

    app.UseAuthentication();

    // Between the two: answers requests whose project cannot be used before authorization reports them as plain 403s.
    app.UseMiddleware<ProjectGuardMiddleware>();

    app.UseAuthorization();

    app.MapControllers();

    // Not a controller: MVC would read a form body before the size of the body is checked.
    app.MapPost(WebhookService.Path + "/{token}", (string token, HttpRequest request, WebhookService webhooks, CancellationToken cancellation) => webhooks.HandleAsync(token, request, cancellation))
       .AllowAnonymous()
       .RequireRateLimiting(StartupExtensions.WebhookRateLimitPolicy)
       .ExcludeFromDescription();

    // Meta checks a webhook's address with a GET when it is saved in an app.
    app.MapGet(WebhookService.Path + "/{token}", (string token, HttpRequest request, WebhookService webhooks, CancellationToken cancellation) => webhooks.VerifyAsync(token, request, cancellation))
       .AllowAnonymous()
       .RequireRateLimiting(StartupExtensions.WebhookRateLimitPolicy)
       .ExcludeFromDescription();

    // Public form and chat pages: the token is in a header, not the path.
    var pages = app.MapGroup(WebhookService.PagesPath).AllowAnonymous().RequireRateLimiting(StartupExtensions.WebhookRateLimitPolicy).ExcludeFromDescription();
    pages.MapPost("/describe", (HttpRequest request, WebhookService webhooks, CancellationToken cancellation) => webhooks.DescribePageAsync(request, cancellation));
    pages.MapPost("/form", (HttpRequest request, WebhookService webhooks, CancellationToken cancellation) => webhooks.SubmitFormAsync(request, cancellation));
    pages.MapPost("/form/{runId:guid}", (Guid runId, HttpRequest request, WebhookService webhooks, CancellationToken cancellation) => webhooks.FormResultAsync(runId, request, cancellation));
    pages.MapPost("/upload", (HttpRequest request, WebhookService webhooks, CancellationToken cancellation) => webhooks.UploadFormFileAsync(request, cancellation)).DisableAntiforgery();
    pages.MapPost("/chat", (HttpRequest request, WebhookService webhooks, CancellationToken cancellation) => webhooks.ChatAsync(request, cancellation));
    pages.MapPost("/chat/{runId:guid}", (Guid runId, HttpRequest request, WebhookService webhooks, CancellationToken cancellation) => webhooks.ChatReplyAsync(runId, request, cancellation));
    pages.MapMethods("/{**path}", ["OPTIONS"], (HttpRequest request, WebhookService webhooks, CancellationToken cancellation) => webhooks.PreflightAsync(request, cancellation));

    // Published apps: the token is in a header. A signed-in user's token is read too, for apps open only to users.
    var apps = app.MapGroup(AppRuntimeService.PublicPath).AllowAnonymous().RequireRateLimiting(StartupExtensions.WebhookRateLimitPolicy).ExcludeFromDescription();
    apps.MapPost("/describe", (HttpRequest request, AppRuntimeService runtime, CancellationToken cancellation) => runtime.DescribeAsync(request, cancellation));
    apps.MapPost("/run", (HttpRequest request, AppRuntimeService runtime, CancellationToken cancellation) => runtime.RunAsync(request, cancellation));
    apps.MapPost("/run/{runId:guid}", (Guid runId, HttpRequest request, AppRuntimeService runtime, CancellationToken cancellation) => runtime.RunResultAsync(runId, request, cancellation));
    apps.MapPost("/data", (HttpRequest request, AppRuntimeService runtime, CancellationToken cancellation) => runtime.DataAsync(request, cancellation));
    apps.MapMethods("/{**path}", ["OPTIONS"], (HttpRequest request, AppRuntimeService runtime) => runtime.Preflight(request));

    // Workflows served as endpoints of their project. The OpenAPI document of the current project needs a sign-in.
    app.MapGet(WorkflowEndpoint.BasePath + "/openapi.json", (HttpRequest request, WebhookService webhooks, CancellationToken cancellation) => webhooks.GetOpenApiAsync(request, cancellation))
       .RequireAuthorization()
       .ExcludeFromDescription();
    app.MapMethods(WorkflowEndpoint.BasePath + "/{project}/{**path}", WorkflowEndpoint.Methods, (string project, string path, HttpRequest request, WebhookService webhooks, CancellationToken cancellation) => webhooks.HandleEndpointAsync(project, path, request, cancellation))
       .AllowAnonymous()
       .RequireRateLimiting(StartupExtensions.WebhookRateLimitPolicy)
       .ExcludeFromDescription();

    // Map SignalR hub
    app.MapHub<JobsHub>(JobsHub.Route).RequireAuthorization();

    // Must come before MapFallbackToFile, otherwise the SPA fallback would swallow /mcp.
    app.MapMilvaionMcp();

    // Before the SPA fallback, which would answer gRPC calls with index.html.
    app.MapWorkerGatewayGrpc(builder.Configuration);

    app.UseScalarWithOpenApi(builder.Configuration);

    // SPA Fallback - Serve React app for all non-API routes
    // Must be LAST (after MapControllers, MapHub, etc.)
    if (serveUi)
        app.MapRuntimeBasePathFallback(spaAssets);

    // Runtime config endpoint — serves base path and other boot-time settings to the SPA.
    // Must be reachable BEFORE authentication so the browser can load it as a plain <script>.
    // Cache-Control: no-store prevents PWA/browser from caching stale config across deployments.
    if (serveUi)
    {
        app.MapGet("/config.js", (IOptions<MilvaionConfig> opts, HttpContext ctx) =>
        {
            // The public prefix, not the path base: this drives the router basename and the base URL for API and
            // SignalR calls, all of which the browser resolves on the far side of any reverse proxy.
            var basePath = (opts.Value.EffectivePublicBasePath ?? string.Empty).TrimEnd('/');
            var js = $"window.__MILVAION_CONFIG__ = {{ basePath: {System.Text.Json.JsonSerializer.Serialize(basePath)} }};";

            ctx.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";

            return Results.Content(js, "application/javascript", System.Text.Encoding.UTF8);
        })
        .ExcludeFromDescription()
        .WithMetadata(new Microsoft.AspNetCore.Routing.RouteNameMetadata("runtime-config"))
        .AllowAnonymous();
    }

    #endregion

    // Prepare the broker before starting the application: RabbitMQ exchanges and queues, or Kafka topics
    await app.Services.GetRequiredService<IMessageTransportInitializer>().InitializeAsync();

    await app.RunAsync();
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    Log.Logger.Error(ex, "Error ");
    Console.WriteLine(ex.Message);

    // Otherwise a crash during startup looks like a clean exit to the orchestrator.
    Environment.ExitCode = 1;
}

