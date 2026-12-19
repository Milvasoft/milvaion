using Fulow.Infrastructure.Services.Workflows;
using Cronos;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Fulow.Ai;
using Fulow.Application;
using Fulow.Application.Features.Ai;
using Fulow.Application.Features.Ai.Assistant;
using Fulow.Application.Features.Ai.FailureAnalysis;
using Fulow.Application.Features.Ai.Summaries;
using Fulow.Application.Interfaces;
using Fulow.Application.Interfaces.Ai;
using Fulow.Application.Interfaces.Messaging;
using Fulow.Application.Interfaces.RabbitMQ;
using Fulow.Application.Interfaces.Coordination;
using Fulow.Application.Utils.Aspects.UserActivityLogAspect;
using Fulow.Application.Utils.Extensions;
using Fulow.Application.Workflows;
using Fulow.Domain;
using Fulow.Infrastructure.BackgroundServices;
using Fulow.Infrastructure.BackgroundServices.Base;
using Fulow.Infrastructure.HealthChecks;
using Fulow.Infrastructure.InternalJobs;
using Fulow.Infrastructure.LazyImpl;
using Fulow.Infrastructure.Persistence.Context;
using Fulow.Infrastructure.Persistence.Repository;
using Fulow.Infrastructure.Services;
using Fulow.Infrastructure.Services.Ai;
using Fulow.Infrastructure.Services.Ai.Agents;
using Fulow.Infrastructure.Services.Alerting;
using Fulow.Infrastructure.Services.Alerting.Channels;
using Fulow.Infrastructure.Services.Monitoring;
using Fulow.Infrastructure.Services.Postgres;
using Fulow.Infrastructure.Services.Projects;
using Fulow.Infrastructure.Services.Kafka;
using Fulow.Infrastructure.Services.Messaging;
using Fulow.Infrastructure.Services.Notifications;
using Fulow.Infrastructure.Services.RabbitMQ;
using Fulow.Infrastructure.Services.Redis;
using Fulow.Infrastructure.Services.Secrets;
using Fulow.Infrastructure.Telemetry;
using Milvasoft.Caching.Builder;
using Milvasoft.Caching.InMemory;
using Milvasoft.Caching.InMemory.Accessor;
using Milvasoft.Caching.Redis;
using Milvasoft.Caching.Redis.Accessor;
using Milvasoft.Core.Abstractions;
using Milvasoft.DataAccess.EfCore;
using Milvasoft.Interception.Decorator;
using Milvasoft.Interception.Ef;
using Milvasoft.JobScheduling;
using Milvasoft.Fulow.Sdk.Utils;
using Milvasoft.Fulow.Sdk.Utils.Kafka;
using Npgsql;
using StackExchange.Redis;

namespace Fulow.Infrastructure;

/// <summary>
/// Infrastructure service collection extensions.
/// </summary>
public static class InfraServiceCollectionExtensions
{
    /// <summary>
    /// Adds infrastructure services.
    /// </summary>
    /// <param name="services"></param>
    /// <param name="configurationManager"></param>
    /// <returns></returns>
    public static IServiceCollection AddInfrastructureServices(this IServiceCollection services, IConfigurationManager configurationManager)
    {
        services.AddScoped<IMilvaLogger, FulowLogger>();
        services.AddScoped<IPermissionManager, PermissionManager>();
        services.AddScoped<IPrivilegeGuard, Application.Utils.PermissionManager.PrivilegeGuard>();
        services.AddScoped<IAccountManager, AccountManager>();
        services.AddScoped<ILookupService, LookupService>();
        services.AddScoped<IUIService, UIService>();
        services.AddScoped<IDeveloperService, DeveloperService>();
        services.AddScoped<ISetupService, Services.Setup.SetupService>();
        services.AddScoped<IExportService, ExportService>();
        services.AddScoped<INotificationService, NotificationService>();
        services.AddScoped<IExternalIdentityService, ExternalIdentityService>();
        services.AddScoped<ILdapAuthenticator, LdapAuthenticator>();
        services.AddScoped<IIdentityProviderTester, Services.Identity.IdentityProviderTester>();
        services.AddHttpClient(Services.Identity.IdentityProviderTester.HttpClientName, client => client.MaxResponseContentBufferSize = Services.Identity.IdentityProviderTester.MaxResponseBytes)
                .ConfigurePrimaryHttpMessageHandler(() => OutboundAddressGuard.CreateHandler(allowPrivate: true));
        services.AddSingleton<Services.Identity.IdentityProviderRegistry>();
        services.AddSingleton<IIdentityProviderRegistry>(sp => sp.GetRequiredService<Services.Identity.IdentityProviderRegistry>());
        services.AddHostedService(sp => sp.GetRequiredService<Services.Identity.IdentityProviderRegistry>());
        services.AddSingleton<Services.Settings.SettingsProvider>();
        services.AddSingleton<ISettingsProvider>(sp => sp.GetRequiredService<Services.Settings.SettingsProvider>());
        services.AddHostedService(sp => sp.GetRequiredService<Services.Settings.SettingsProvider>());
        services.AddHostedService<ApiKeyExpiryMonitorService>();
        services.AddHostedService<JobMisfireMonitorService>();
        services.AddHostedService<InactiveExternalUserCleanupService>();

        services.AddTransient(typeof(Lazy<>), typeof(FulowLazy<>));

        services.AddDataAccessServices(configurationManager);

        services.AddFulow(configurationManager);

        var usesRedis = GetCoordinationType(configurationManager) == CoordinationType.Redis;
        var caching = services.AddMilvaCaching(configurationManager);

        // The response cache only holds database statistics, so without Redis each instance keeps its own.
        if (usesRedis)
            caching.WithRedisAccessor();
        else
            caching.WithInMemoryAccessor();

        services.AddMilvaInterception(ApplicationAssembly.Assembly, configurationManager)
                .WithLogInterceptor()
                .WithResponseInterceptor()
                .WithCacheInterceptor()
                .WithTransactionInterceptor()
                .WithActivityInterceptor()
                .WithInterceptor<UserActivityLogInterceptor>()
                .PostConfigureInterceptionOptions(opt =>
                {
                    opt.Response.GenerateMetadataFunc = FulowExtensions.GenerateMetadata;
                    opt.Cache.CacheAccessorType = usesRedis ? typeof(IRedisAccessor) : typeof(IMemoryCacheAccessor);
                })
                .PostConfigureTransactionInterceptionOptions(opt =>
                {
                    opt.DbContextType = typeof(FulowDbContext);
                });

        services.AddMilvaCronJob<RedisStatSyncJob>(c =>
        {
            c.TimeZoneInfo = TimeZoneInfo.Utc;
            c.CronExpression = @"0 */30 * * * *"; // Every 30 min
            c.CronFormat = CronFormat.IncludeSeconds;
        });

        return services;
    }

    /// <summary>
    /// Adds data access services.
    /// </summary>
    /// <param name="services"></param>
    /// <param name="configurationManager"></param>
    /// <returns></returns>
    private static IServiceCollection AddDataAccessServices(this IServiceCollection services, IConfigurationManager configurationManager)
    {
        var connectionString = configurationManager.GetConnectionString("DefaultConnectionString");

        services.ConfigureMilvaDataAccess(configurationManager)
                .PostConfigureMilvaDataAccess(opt =>
                {
                    opt.GetCurrentUserNameMethod = User.GetCurrentUser;
                })
                .AddInjectedDbContext<FulowDbContext>();

        var dataSource = new NpgsqlDataSourceBuilder(connectionString).ConfigureJsonOptions(WorkflowJson.StorageOptions).EnableDynamicJson().Build();

        // Shared with the PostgreSQL coordination store and transport, so the application has one connection pool.
        services.AddSingleton(dataSource);

        services.AddPooledDbContextFactory<FulowDbContext>((provider, options) =>
        {
            options.ConfigureWarnings(warnings => { warnings.Log(RelationalEventId.PendingModelChangesWarning); });

            options.UseNpgsql(dataSource, b => b.MigrationsHistoryTable(TableNames.EfMigrationHistory).MigrationsAssembly("Fulow.Api").EnableRetryOnFailure())
                   .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTrackingWithIdentityResolution);
        });

        services.AddMemoryCache();
        services.Configure<ProjectsOptions>(configurationManager.GetSection(ProjectsOptions.SectionKey));
        services.AddSingleton<IProjectsFeature, ProjectsFeature>();
        services.AddSingleton<IProjectContext, ProjectContext>();
        services.AddSingleton<IProjectDirectory, ProjectDirectory>();
        services.AddSingleton<IWorkerProjectDirectory, WorkerProjectDirectory>();

        services.AddScoped<FulowDbContextScopedFactory>();
        services.AddScoped(sp => sp.GetRequiredService<FulowDbContextScopedFactory>().CreateDbContext());

        services.AddScoped(typeof(IFulowRepositoryBase<>), typeof(FulowRepositoryBase<>));
        services.AddScoped<IFulowDbContextAccessor, FulowDbContextAccessor>();

        return services;
    }

    /// <summary>
    /// Add whole fulow components.
    /// </summary>
    /// <param name="services"></param>
    /// <param name="configuration"></param>
    /// <returns></returns>
    public static IServiceCollection AddFulow(this IServiceCollection services, IConfiguration configuration)
    {
        // Add health checks
        var healthChecks = services.AddHealthChecks()
                                   .AddCheck<DbContextHealthCheck>("PostgreSQL", tags: ["database", "sql"]);

        if (GetCoordinationType(configuration) == CoordinationType.Redis)
            healthChecks.AddCheck<RedisHealthCheck>("Redis", tags: ["redis", "cache"]);

        // The PostgreSQL transport is covered by the database check.
        switch (GetTransportType(configuration))
        {
            case MessageTransportType.Kafka:
                healthChecks.AddCheck<KafkaHealthCheck>("Kafka", tags: ["kafka", "messaging"]);
                break;
            case MessageTransportType.RabbitMQ:
                healthChecks.AddCheck<RabbitMQHealthCheck>("RabbitMQ", tags: ["rabbitmq", "messaging"]);
                break;
        }

        services.AddOptions<FulowConfig>().Bind(configuration.GetSection(nameof(FulowConfig))).ValidateDataAnnotations();

        services.AddScoped<IAdminService, AdminService>();
        services.AddSingleton<IMemoryStatsRegistry, MemoryStatsRegistry>();

        // Register background service telemetry metrics
        services.AddSingleton<BackgroundServiceMetrics>();

        services.AddAiProviders(configuration);
        services.AddSingleton<IAiJobConnectionExpander, AiJobConnectionExpander>();
        services.AddSingleton<IConnectorJobExpander, Services.Connectors.ConnectorJobExpander>();
        services.AddOptions<ConnectorOAuthOptions>().Bind(configuration.GetSection(ConnectorOAuthOptions.SectionKey));
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IConnectorOAuthService, Services.Connectors.ConnectorOAuthService>();
        services.AddHttpClient(Services.Connectors.ConnectorOAuthService.ClientName, client => client.Timeout = Timeout.InfiniteTimeSpan)
                .ConfigurePrimaryHttpMessageHandler(() => OutboundAddressGuard.CreateHandler(allowPrivate: false))
                .RemoveAllLoggers();
        services.AddSingleton<IConnectorDocumentFetcher, Services.Connectors.ConnectorDocumentFetcher>();
        services.AddHttpClient(Services.Connectors.ConnectorDocumentFetcher.ClientName, client => client.Timeout = TimeSpan.FromSeconds(15))
                .ConfigurePrimaryHttpMessageHandler(() => OutboundAddressGuard.CreateHandler(allowPrivate: false))
                .RemoveAllLoggers();
        services.AddSingleton<IAiBudgetGuard, AiBudgetGuard>();
        services.AddSingleton<IAiUsageRecorder, AiUsageRecorder>();
        services.AddSingleton<IAiConnectionClient, AiConnectionClient>();
        services.AddScoped<Application.Interfaces.Knowledge.IKnowledgeService, Services.Knowledge.KnowledgeService>();
        services.AddHostedService<KnowledgeIngestionService>();
        services.AddOptions<AssistantOptions>().Bind(configuration.GetSection(AssistantOptions.SectionKey));
        services.AddScoped<ProjectSecretMasking>();
        services.AddScoped<FailureAnalysisSource>();
        services.AddScoped<SummarySource>();
        services.AddScoped<AssistantSubjectSource>();
        services.AddScoped<IAssistantService, AssistantService>();
        services.AddScoped<IAssistantTourService, AssistantTourService>();
        services.AddScoped<IAssistantMemory, AssistantMemory>();
        services.AddAgents(configuration);
        services.AddHostedService<AiEvalRunService>();

        services.AddSecretReferences(configuration)
                .AddCoordination(configuration)
                .AddMessageTransport(configuration)
                .AddExecutionGate(configuration)
                .AddAlerting(configuration)
                .AddJobDispatcher(configuration)
                .AddWorkflowEngine(configuration)
                .AddEventTriggers(configuration)
                .AddZombieOccurrenceDetector(configuration)
                .AddFailedOccurrenceHandler(configuration)
                .AddWorkerAutoDiscovery(configuration)
                .AddLogCollector(configuration)
                .AddStatusTracker(configuration)
                .AddExternalJobTracker(configuration);

        Services.Files.FileStoreServiceCollectionExtensions.AddFileStore(services, configuration);

        return services;
    }

    /// <summary>
    /// Puts the execution gate (concurrency keys, groups, rate limits) in front of the job publisher of the transport, and
    /// starts the service that sends waiting runs. Must come after the transport.
    /// </summary>
    public static IServiceCollection AddExecutionGate(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<Services.Execution.ExecutionGateOptions>().Bind(configuration.GetSection(Services.Execution.ExecutionGateOptions.SectionKey));
        services.AddMemoryCache();
        services.AddSingleton<Services.Execution.IExecutionGate, Services.Execution.ExecutionGate>();

        // Rate limit units are counted where the other coordination state lives: Redis, or PostgreSQL without it.
        if (GetCoordinationType(configuration) == CoordinationType.Postgres)
            services.AddSingleton<Application.Execution.IRateLimitCounters, Services.Execution.PostgresRateLimitCounters>();
        else
            services.AddSingleton<Application.Execution.IRateLimitCounters, Services.Execution.RedisRateLimitCounters>();

        services.AddSingleton<Services.Execution.RateLimitGate>();
        services.AddSingleton<Services.Execution.IRateLimitGate>(sp => sp.GetRequiredService<Services.Execution.RateLimitGate>());
        services.AddSingleton<Application.Execution.IRateLimitSpender>(sp => sp.GetRequiredService<Services.Execution.RateLimitGate>());

        var transport = services.LastOrDefault(d => d.ServiceType == typeof(IJobPublisher));

        if (transport != null)
        {
            services.Remove(transport);
            services.AddSingleton<IJobPublisher>(sp => new Services.Execution.GatedJobPublisher(CreateFromDescriptor<IJobPublisher>(sp, transport),
                                                                                              sp.GetRequiredService<Services.Execution.IExecutionGate>(),
                                                                                              sp.GetRequiredService<IJobCancellationService>(),
                                                                                              sp.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>()));
        }

        services.AddHostedService<Services.Execution.ExecutionGateReleaseService>();

        // Durable execution: suspended occurrences are sent again through the gate, so their limits apply on every resume.
        services.AddOptions<Services.Execution.DurableExecutionOptions>().Bind(configuration.GetSection(Services.Execution.DurableExecutionOptions.SectionKey));
        services.AddSingleton<Application.Execution.IDurableExecution, Services.Execution.DurableExecutionService>();
        services.AddHostedService<Services.Execution.DurableResumeService>();

        return services;
    }

    private static T CreateFromDescriptor<T>(IServiceProvider sp, ServiceDescriptor descriptor) where T : class
        => descriptor.ImplementationInstance as T
           ?? (descriptor.ImplementationFactory != null ? (T)descriptor.ImplementationFactory(sp) : (T)ActivatorUtilities.CreateInstance(sp, descriptor.ImplementationType!));

    /// <summary>
    /// Registers job dispatcher background service.
    /// </summary>
    /// <param name="services">Service collection</param>
    /// <param name="configuration">Configuration</param>
    /// <returns>Service collection for chaining</returns>
    public static IServiceCollection AddJobDispatcher(this IServiceCollection services, IConfiguration configuration)
    {
        // Configure JobDispatcherOptions from appsettings
        services.AddOptions<JobDispatcherOptions>().Bind(configuration.GetSection(JobDispatcherOptions.SectionKey)).ValidateDataAnnotations();

        // Register Dispatcher Control Service as Singleton (runtime control)
        services.AddSingleton<IDispatcherControlService, DispatcherControlService>();

        // Register the job dispatcher background service
        services.AddHostedService<JobDispatcherService>();

        return services;
    }

    /// <summary>
    /// Registers zombie occurrence detector background service.
    /// </summary>
    /// <param name="services">Service collection</param>
    /// <param name="configuration">Configuration</param>
    /// <returns>Service collection for chaining</returns>
    public static IServiceCollection AddZombieOccurrenceDetector(this IServiceCollection services, IConfiguration configuration)
    {
        // Add zombie occurrence detector service
        services.AddOptions<ZombieOccurrenceDetectorOptions>().Bind(configuration.GetSection(ZombieOccurrenceDetectorOptions.SectionKey)).ValidateDataAnnotations();

        services.AddHostedService<ZombieOccurrenceDetectorService>();

        return services;
    }

    /// <summary>
    /// Registers event triggers of workflows: the flow trigger hooks, the test of a trigger and the background service that
    /// runs polling, mail, file and queue triggers.
    /// </summary>
    /// <param name="services">Service collection</param>
    /// <param name="configuration">Configuration</param>
    /// <returns>Service collection for chaining</returns>
    public static IServiceCollection AddEventTriggers(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<EventTriggerOptions>().Bind(configuration.GetSection(EventTriggerOptions.SectionKey)).ValidateDataAnnotations();

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<Services.Triggers.EventTriggerStore>();
        services.AddSingleton<Application.Interfaces.Workflows.IEventTriggerStore>(sp => sp.GetRequiredService<Services.Triggers.EventTriggerStore>());
        services.AddSingleton<Services.Triggers.EventTriggerSecrets>();
        services.AddSingleton<Services.Triggers.EventTriggerFirer>();
        services.AddSingleton<Services.Triggers.FlowTriggerDispatcher>();
        services.AddSingleton<Application.Interfaces.Workflows.IFlowTriggerDispatcher>(sp => sp.GetRequiredService<Services.Triggers.FlowTriggerDispatcher>());
        services.AddSingleton<Services.Triggers.Sources.HttpPollingSource>();
        services.AddSingleton<Services.Triggers.Sources.JobPollingSource>();
        services.AddSingleton<Services.Triggers.Sources.ConnectorPollingSource>();
        services.AddSingleton<Services.Triggers.Sources.ImapMailSource>();
        services.AddSingleton<Services.Triggers.Sources.FileSourceFactory>();
        services.AddSingleton<Services.Triggers.Sources.QueueConsumerFactory>();
        services.AddSingleton<Services.Triggers.EventTriggerChecker>();
        services.AddSingleton<Services.Triggers.QueueTriggerRunner>();
        services.AddSingleton<Application.Interfaces.Workflows.IEventTriggerTester, Services.Triggers.EventTriggerTester>();
        services.AddSingleton<Application.Interfaces.Workflows.IEventTriggerResources, Services.Triggers.EventTriggerResources>();

        services.AddHttpClient(Services.Triggers.Sources.HttpPollingSource.ClientName, client => client.Timeout = Timeout.InfiniteTimeSpan)
                .ConfigurePrimaryHttpMessageHandler(sp => OutboundAddressGuard.CreateHandler(sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<EventTriggerOptions>>().Value.AllowPrivateAddresses))
                .RemoveAllLoggers();

        services.AddHostedService<EventTriggerService>();

        return services;
    }

    /// <summary>
    /// Registers workflow engine background service for DAG execution.
    /// </summary>
    /// <param name="services">Service collection</param>
    /// <param name="configuration">Configuration</param>
    /// <returns>Service collection for chaining</returns>
    public static IServiceCollection AddWorkflowEngine(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<WorkflowEngineOptions>().Bind(configuration.GetSection(WorkflowEngineOptions.SectionKey)).ValidateDataAnnotations();

        services.AddSingleton<Application.Interfaces.Workflows.IWorkflowEngineSignal, Services.Workflows.WorkflowEngineSignal>();
        services.AddScoped<Services.Workflows.WorkflowApprovalStore>();
        services.AddScoped<Application.Interfaces.Workflows.IWorkflowPayloadStore, Services.Workflows.WorkflowPayloadStore>();
        services.AddScoped<Application.Interfaces.Approvals.IApprovalRecordStore>(sp => sp.GetRequiredService<Services.Workflows.WorkflowApprovalStore>());
        services.AddScoped<Application.Interfaces.Workflows.IWorkflowApprovalResponder>(sp => sp.GetRequiredService<Services.Workflows.WorkflowApprovalStore>());
        services.AddScoped<Services.Workflows.WorkflowApprovalNotifier>();
        services.AddHostedService<WorkflowEngineService>();

        // Agent nodes: the engine starts their jobs and workflows.
        services.AddSingleton<IAgentWork, Services.Workflows.WorkflowAgentWork>();
        services.AddHostedService<WorkflowAgentService>();
        services.AddSingleton<Fulow.Application.Features.Ai.Agent.BackgroundAgentEvents>();
        services.AddHostedService<BackgroundAgentService>();

        // Knowledge nodes: they call the embedding model, so they run outside the engine pass.
        services.AddSingleton<WorkflowNodeWake>();
        services.AddHostedService<WorkflowKnowledgeService>();

        return services;
    }

    /// <summary>
    /// Registers failed job handler background service.
    /// </summary>
    /// <param name="services">Service collection</param>
    /// <param name="configuration">Configuration</param>
    /// <returns>Service collection for chaining</returns>
    public static IServiceCollection AddFailedOccurrenceHandler(this IServiceCollection services, IConfiguration configuration)
    {
        // Add failed job handler service
        services.AddOptions<FailedOccurrenceHandlerOptions>().Bind(configuration.GetSection(FailedOccurrenceHandlerOptions.SectionKey)).ValidateDataAnnotations();

        services.AddHostedService<FailedOccurrenceHandler>();

        // Jira issues of failed executions: opened, commented on and closed off the request and the consumer.
        services.AddSingleton<Services.IssueTracking.IssueTrackerQueue>();
        services.AddScoped<Services.IssueTracking.IssueTracker>();
        services.AddScoped<IIssueTracker>(sp => sp.GetRequiredService<Services.IssueTracking.IssueTracker>());
        services.AddHostedService<Services.IssueTracking.IssueTrackerWorker>();

        return services;
    }

    /// <summary>
    /// Registers worker auto discovery background service.
    /// </summary>
    /// <param name="services">Service collection</param>
    /// <param name="configuration">Configuration</param>
    /// <returns>Service collection for chaining</returns>
    public static IServiceCollection AddWorkerAutoDiscovery(this IServiceCollection services, IConfiguration configuration)
    {
        // Add worker auto discovery service
        services.AddOptions<WorkerAutoDiscoveryOptions>().Bind(configuration.GetSection(WorkerAutoDiscoveryOptions.SectionKey)).ValidateDataAnnotations();

        services.AddHostedService<WorkerAutoDiscoveryService>();

        return services;
    }

    /// <summary>
    /// Registers log collector background service.
    /// </summary>
    /// <param name="services">Service collection</param>
    /// <param name="configuration">Configuration</param>
    /// <returns>Service collection for chaining</returns>
    public static IServiceCollection AddLogCollector(this IServiceCollection services, IConfiguration configuration)
    {
        // Add log collector service
        services.AddOptions<LogCollectorOptions>().Bind(configuration.GetSection(LogCollectorOptions.SectionKey)).ValidateDataAnnotations();

        services.AddHostedService<LogCollectorService>();

        return services;
    }

    /// <summary>
    /// Registers occurrence status tracker background service.
    /// </summary>
    /// <param name="services">Service collection</param>
    /// <param name="configuration">Configuration</param>
    /// <returns>Service collection for chaining</returns>
    public static IServiceCollection AddStatusTracker(this IServiceCollection services, IConfiguration configuration)
    {
        // Add status collector service
        services.AddOptions<StatusTrackerOptions>().Bind(configuration.GetSection(StatusTrackerOptions.SectionKey)).ValidateDataAnnotations();

        // Add job auto-disable (circuit breaker) options
        services.AddOptions<JobAutoDisableOptions>().Bind(configuration.GetSection(JobAutoDisableOptions.SectionKey)).ValidateDataAnnotations();

        services.AddHostedService<StatusTrackerService>();

        return services;
    }

    /// <summary>
    /// Registers external job consumer background service.
    /// Consumes job registration and occurrence messages from Quartz/Hangfire workers.
    /// </summary>
    /// <param name="services">Service collection</param>
    /// <param name="configuration">Configuration</param>
    /// <returns>Service collection for chaining</returns>
    public static IServiceCollection AddExternalJobTracker(this IServiceCollection services, IConfiguration configuration)
    {
        // Configure ExternalJobTrackerOptions from appsettings
        services.AddOptions<ExternalJobTrackerOptions>().Bind(configuration.GetSection(ExternalJobTrackerOptions.SectionKey)).ValidateDataAnnotations();

        // Register the external job tracker background service
        services.AddHostedService<ExternalJobTrackerService>();

        return services;
    }

    /// <summary>
    /// Registers alerting services for multi-channel notifications.
    /// </summary>
    /// <param name="services">Service collection</param>
    /// <param name="configuration">Configuration</param>
    /// <returns>Service collection for chaining</returns>
    public static IServiceCollection AddAlerting(this IServiceCollection services, IConfiguration configuration)
    {
        // Configure AlertingOptions from appsettings
        services.AddOptions<AlertingOptions>().Bind(configuration.GetSection(AlertingOptions.SectionKey)).ValidateDataAnnotations();

        // Optional delivery of e-mails and internal notifications through Notifike
        services.AddOptions<NotifikeOptions>().Bind(configuration.GetSection(NotifikeOptions.SectionKey));
        services.AddWebhookClient(nameof(NotifikeTransport));
        services.AddSingleton<INotifikeTransport, NotifikeTransport>();

        // Register HttpClient for alert channels
        services.AddWebhookClient(nameof(GoogleChatAlertChannel));
        services.AddWebhookClient(nameof(SlackAlertChannel));
        services.AddWebhookClient(nameof(TeamsAlertChannel));
        services.AddWebhookClient(nameof(CrewhallAlertChannel));
        services.AddWebhookClient(HttpNotificationChannel.HttpClientName);

        // Approval links. The workflow engine registers the store that holds the approvals.
        services.AddScoped<Application.Interfaces.Approvals.IApprovalLinkService, Services.Approvals.ApprovalLinkService>();
        services.AddScoped<Application.Interfaces.Approvals.IApproverRoleChecker, Services.Approvals.ApproverRoleChecker>();
        services.TryAddScoped<Application.Interfaces.Approvals.IApprovalRecordStore, Services.Approvals.NoApprovalRecordStore>();

        // Channels added in the panel
        services.AddScoped<Application.Features.NotificationChannels.NotificationChannelAccess>();
        services.AddScoped<Application.Features.Projects.ProjectCaller>();
        services.AddScoped<IProjectAdministration, ProjectAdministration>();
        services.AddScoped<IImportStore, Services.Importing.ImportStore>();
        services.AddScoped<Application.KeyValue.IKvRepository, Services.KeyValue.KvRepository>();
        services.AddScoped<Application.KeyValue.IKvStore, Application.KeyValue.KvStore>(sp => new Application.KeyValue.KvStore(sp.GetRequiredService<Application.KeyValue.IKvRepository>()));
        services.AddGitSync();
        services.AddAuditTrail();
        services.AddSingleton<NotificationChannelFactory>();
        services.AddSingleton<NotificationChannelRegistry>();
        services.AddSingleton<INotificationChannelRegistry>(sp => sp.GetRequiredService<NotificationChannelRegistry>());
        services.AddHostedService(sp => sp.GetRequiredService<NotificationChannelRegistry>());

        // Register alert channels as Singleton (they are stateless and can be safely shared)
        services.AddSingleton<IAlertChannel, GoogleChatAlertChannel>();
        services.AddSingleton<IAlertChannel, SlackAlertChannel>();
        services.AddSingleton<IAlertChannel, TeamsAlertChannel>();
        services.AddSingleton<IAlertChannel, EmailAlertChannel>();
        services.AddSingleton<IAlertChannel, InternalNotificationAlertChannel>();
        services.AddSingleton<IAlertChannel, CrewhallAlertChannel>();

        // Register the alert notifier orchestrator as Singleton
        services.AddSingleton<IAlertNotifier, AlertNotifier>();

        return services;
    }

    /// <summary>
    /// Adds the AI providers. Base URLs are typed in by project members: no metadata services, no private addresses unless
    /// allowed, no redirects (they would carry the key elsewhere) and no answers without end.
    /// </summary>
    public static IServiceCollection AddAiProviders(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddFulowAi();
        services.AddOptions<AiOptions>().Bind(configuration.GetSection(AiOptions.SectionKey));
        // Connections an administrator allowed a private address use the second client. Neither contacts link-local addresses.
        foreach (var (name, perConnection) in new[] { (AiServiceCollectionExtensions.HttpClientName, false), (AiServiceCollectionExtensions.PrivateNetworkHttpClientName, true) })
        {
            services.AddHttpClient(name)
                    .ConfigurePrimaryHttpMessageHandler(sp => OutboundAddressGuard.CreateHandler(perConnection || sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<AiOptions>>().Value.AllowPrivateAddresses))
                    .AddHttpMessageHandler(sp => new ResponseLimitHandler(sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<AiOptions>>().Value.MaxAnswerBytes))
                    .RemoveAllLoggers();
        }

        return services;
    }

    /// <summary>
    /// Adds the agent steps. The workflow engine registers <see cref="IAgentWork"/>.
    /// </summary>
    private static void AddAgents(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AgentOptions>().Bind(configuration.GetSection(AgentOptions.SectionKey));
        services.TryAddSingleton<IAgentWork, NoAgentWork>();
        services.AddSingleton<IAgentMcp, AgentMcpClient>();
        services.AddSingleton<IAgentRunner, AgentRunner>();

        services.AddHttpClient(AgentMcpClient.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(sp => OutboundAddressGuard.CreateHandler(sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<AgentOptions>>().Value.AllowPrivateMcpAddresses))
                .RemoveAllLoggers();
    }

    /// <summary>
    /// Adds the HTTP clients of a channel: short timeout, no redirects, limited answer size, no link-local addresses, and
    /// for channels of a project no private ones. The addresses carry keys, so
    /// the requests are kept out of the HttpClient logs.
    /// </summary>
    private static void AddWebhookClient(this IServiceCollection services, string name)
    {
        Add(name, allowPrivate: true);
        Add(name + ProjectHttpClientFactory.Suffix, allowPrivate: false);

        void Add(string clientName, bool allowPrivate) => services.AddHttpClient(clientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
            client.MaxResponseContentBufferSize = 256 * 1024;
        })
        .ConfigurePrimaryHttpMessageHandler(() => OutboundAddressGuard.CreateHandler(allowPrivate))
        .RemoveAllLoggers();
    }

    /// <summary>
    /// The configured coordination store (<c>FulowConfig:Coordination:Type</c>), Redis when unset.
    /// </summary>
    public static CoordinationType GetCoordinationType(IConfiguration configuration)
        => configuration.GetSection(CoordinationOptions.SectionKey).Get<CoordinationOptions>()?.Type ?? CoordinationType.Redis;

    /// <summary>
    /// Registers the coordination store selected by <c>FulowConfig:Coordination:Type</c>: Redis (default) or PostgreSQL.
    /// </summary>
    /// <param name="services">Service collection</param>
    /// <param name="configuration">Configuration</param>
    /// <returns>Service collection for chaining</returns>
    public static IServiceCollection AddCoordination(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<CoordinationOptions>().Bind(configuration.GetSection(CoordinationOptions.SectionKey));

        return GetCoordinationType(configuration) == CoordinationType.Postgres
            ? services.AddPostgresCoordination()
            : services.AddRedisStorage(configuration);
    }

    /// <summary>
    /// Registers the coordination services on the application database.
    /// </summary>
    /// <param name="services">Service collection</param>
    /// <returns>Service collection for chaining</returns>
    public static IServiceCollection AddPostgresCoordination(this IServiceCollection services)
    {
        services.AddSingleton<PostgresOutageGuard>();
        services.AddSingleton<IKeyValueStore, PostgresKeyValueStore>();
        services.TryAddSingleton<PostgresSignalBus>();
        services.AddSingleton<ISignalBus>(sp => sp.GetRequiredService<PostgresSignalBus>());
        services.AddSingleton<IWorkerStore, PostgresWorkerStore>();
        services.AddSingleton<ISchedulerStore, PostgresSchedulerStore>();
        services.AddSingleton<ILockService, PostgresLockService>();
        services.AddSingleton<ICancellationBus, PostgresCancellationBus>();
        services.AddSingleton<IJobCancellationService, PostgresJobCancellationService>();
        services.AddSingleton<IStatsStore, PostgresStatsStore>();
        services.AddHostedService<PostgresCoordinationCleanupService>();

        return services;
    }

    /// <summary>
    /// Registers Redis services for job scheduling.
    /// </summary>
    /// <param name="services">Service collection</param>
    /// <param name="configuration">Configuration</param>
    /// <returns>Service collection for chaining</returns>
    public static IServiceCollection AddRedisStorage(this IServiceCollection services, IConfiguration configuration)
    {
        if (configuration.GetSection(RedisOptions.SectionKey).Get<RedisOptions>() == null)
            throw new InvalidOperationException("Redis configuration section is missing or invalid.");

        // Configure RedisOptions from appsettings
        services.AddOptions<RedisOptions>().Bind(configuration.GetSection(RedisOptions.SectionKey)).ValidateDataAnnotations();

        // Register StackExchange.Redis IConnectionMultiplexer
        services.AddSingleton<IConnectionMultiplexer>(sp =>
        {
            var config = configuration.GetSection(RedisOptions.SectionKey).Get<RedisOptions>();
            var connectionString = string.IsNullOrEmpty(config.Password) ? config.ConnectionString : $"{config.ConnectionString},password={config.Password}";

            // Parse configuration options and make connection resilient to startup ordering
            var options = ConfigurationOptions.Parse(connectionString);

            options.AbortOnConnectFail = false; // allow multiplexer to keep retrying
            options.ConnectRetry = 3;
            options.KeepAlive = 60;

            return ConnectionMultiplexer.Connect(options);
        });

        // Register RedisConnectionService as singleton (manages connection pooling)
        services.AddSingleton<RedisConnectionService>();

        // Register Circuit Breaker for Redis resilience
        services.AddSingleton<IRedisCircuitBreaker, RedisCircuitBreaker>();

        // Register Redis services as singletons (stateless, thread-safe)
        // Register Redis-based worker tracking service
        services.AddSingleton<IWorkerStore, RedisWorkerService>();
        services.AddSingleton<ISchedulerStore, RedisSchedulerService>();
        services.AddSingleton<ILockService, RedisLockService>();
        services.AddSingleton<ICancellationBus, RedisCancellationService>();
        services.AddSingleton<IStatsStore, RedisStatsService>();
        services.AddSingleton<IJobCancellationService, JobCancellationService>();
        services.AddSingleton<IKeyValueStore, RedisKeyValueStore>();
        services.AddSingleton<ISignalBus, RedisSignalBus>();

        return services;
    }

    /// <summary>
    /// The configured message transport (<c>FulowConfig:Transport:Type</c>), RabbitMQ when unset.
    /// </summary>
    public static MessageTransportType GetTransportType(IConfiguration configuration)
        => configuration.GetSection(TransportOptions.SectionKey).Get<TransportOptions>()?.Type ?? MessageTransportType.RabbitMQ;

    /// <summary>
    /// Registers the message transport selected by <c>FulowConfig:Transport:Type</c>: RabbitMQ (default), Kafka or PostgreSQL.
    /// </summary>
    /// <param name="services">Service collection</param>
    /// <param name="configuration">Configuration</param>
    /// <returns>Service collection for chaining</returns>
    public static IServiceCollection AddMessageTransport(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<TransportOptions>().Bind(configuration.GetSection(TransportOptions.SectionKey));

        return GetTransportType(configuration) switch
        {
            MessageTransportType.Kafka => services.AddKafka(configuration),
            MessageTransportType.Postgres => services.AddPostgresTransport(configuration),
            MessageTransportType.Http => throw new InvalidOperationException("FulowConfig:Transport:Type cannot be Http. Use Postgres: HTTP workers connect to its gateway."),
            MessageTransportType.Grpc => throw new InvalidOperationException("FulowConfig:Transport:Type cannot be Grpc. Use Postgres or RabbitMQ: gRPC workers connect to their gateway (WorkerGateway:Grpc:Enabled)."),
            _ => services.AddRabbitMQ(configuration)
        };
    }

    /// <summary>
    /// Registers the PostgreSQL message transport on the application database.
    /// </summary>
    /// <param name="services">Service collection</param>
    /// <param name="configuration">Configuration</param>
    /// <returns>Service collection for chaining</returns>
    public static IServiceCollection AddPostgresTransport(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<PostgresTransportOptions>().Bind(configuration.GetSection(PostgresTransportOptions.SectionKey));

        services.TryAddSingleton<PostgresSignalBus>();
        services.AddSingleton<PostgresMessageQueue>();
        services.AddSingleton<IJobPublisher, PostgresJobPublisher>();
        services.AddSingleton<IMessageConsumerTransport, PostgresConsumerTransport>();
        services.AddSingleton<IMessageTransportInitializer, PostgresTransportInitializer>();
        services.AddSingleton<IQueueDepthMonitor, PostgresQueueDepthMonitor>();
        services.AddSingleton<WorkerGatewayService>();
        services.AddSingleton<IWorkerGatewayOperations>(sp => sp.GetRequiredService<WorkerGatewayService>());
        services.AddSingleton<PostgresTransportMaintenanceService>();
        services.AddHostedService(sp => sp.GetRequiredService<PostgresTransportMaintenanceService>());

        return services;
    }

    /// <summary>
    /// Registers Kafka services for job dispatching and consuming.
    /// </summary>
    /// <param name="services">Service collection</param>
    /// <param name="configuration">Configuration</param>
    /// <returns>Service collection for chaining</returns>
    public static IServiceCollection AddKafka(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<KafkaOptions>().Bind(configuration.GetSection(KafkaOptions.SectionKey));

        services.AddSingleton<KafkaClientFactory>();
        services.AddSingleton<KafkaLagReader>();
        services.AddSingleton<IJobPublisher, KafkaJobPublisher>();
        services.AddSingleton<IMessageConsumerTransport, KafkaConsumerTransport>();
        services.AddSingleton<IMessageTransportInitializer, KafkaTransportInitializer>();
        services.AddSingleton<IQueueDepthMonitor, KafkaQueueDepthMonitor>();

        return services;
    }

    /// <summary>
    /// Registers RabbitMQ services for job dispatching.
    /// </summary>
    /// <param name="services">Service collection</param>
    /// <param name="configuration">Configuration</param>
    /// <returns>Service collection for chaining</returns>
    public static IServiceCollection AddRabbitMQ(this IServiceCollection services, IConfiguration configuration)
    {
        if (configuration.GetSection(RabbitMQOptions.SectionKey).Get<RabbitMQOptions>() == null)
            throw new InvalidOperationException("RabbitMQ configuration section is missing or invalid.");

        // Configure RabbitMQOptions from appsettings
        services.AddOptions<RabbitMQOptions>().Bind(configuration.GetSection(RabbitMQOptions.SectionKey)).ValidateDataAnnotations();

        // Register RabbitMQConnectionFactory as singleton
        services.AddSingleton<RabbitMQConnectionFactory>();

        // Register IRabbitMQPublisher as singleton (thread-safe)
        services.AddSingleton<IRabbitMQPublisher, RabbitMQPublisher>();
        services.AddSingleton<IJobPublisher>(sp => sp.GetRequiredService<IRabbitMQPublisher>());
        services.AddSingleton<IMessageConsumerTransport, RabbitMQConsumerTransport>();
        services.AddSingleton<IMessageTransportInitializer, RabbitMQTransportInitializer>();

        // Register Queue Monitoring Service
        services.AddHttpClient(RabbitMQManagementClient._httpClientName);
        services.AddSingleton<RabbitMQManagementClient>();
        services.AddSingleton<IQueueDepthMonitor, QueueDepthMonitor>();

        // Worker gateway (HTTP and gRPC workers) bridged to the RabbitMQ queues and the coordination store.
        services.AddOptions<Services.RabbitMQ.Gateway.RabbitMQGatewayOptions>().Bind(configuration.GetSection(Services.RabbitMQ.Gateway.RabbitMQGatewayOptions.SectionKey));
        services.AddSingleton<Services.RabbitMQ.Gateway.IWorkerGatewayDirectory, Services.RabbitMQ.Gateway.WorkerGatewayDirectory>();
        services.AddSingleton<Services.RabbitMQ.Gateway.IGatewayBroker, Services.RabbitMQ.Gateway.RabbitMQGatewayBroker>();
        services.AddSingleton<Services.RabbitMQ.Gateway.RabbitMQWorkerGatewayService>();
        services.AddSingleton<IWorkerGatewayOperations>(sp => sp.GetRequiredService<Services.RabbitMQ.Gateway.RabbitMQWorkerGatewayService>());

        return services;
    }
}
