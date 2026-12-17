using Microsoft.EntityFrameworkCore;
using Fulow.Application.Interfaces;
using Fulow.Domain;
using Fulow.Domain.ContentManagement;
using Fulow.Domain.UI;
using Milvasoft.DataAccess.EfCore.Bulk.DbContextBase;
using Milvasoft.DataAccess.EfCore.Configuration;
using System.Linq.Expressions;

namespace Fulow.Infrastructure.Persistence.Context;

/// <summary>
/// Handles all database operations. Inherits <see cref="FulowDbContext"/>
/// </summary>
///
/// <remarks>
/// <para> You must register <see cref="IDataAccessConfiguration"/> in your application startup. </para>
/// <para> If <see cref="IDataAccessConfiguration"/>'s AuditDeleter, AuditModifier or AuditCreator is true
///        and HttpMethod is POST,PUT or DELETE it will gets performer user in constructor from database.
///        This can affect performance little bit. But you want audit every record easily you must use this :( </para>
/// </remarks>
public class FulowDbContext(DbContextOptions options) : MilvaBulkDbContext(options)
{
#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member
    public DbSet<MigrationHistory> MigrationHistory { get; set; }
    public DbSet<EfMigrationHistory> EfMigrationHistory { get; set; }
    public DbSet<ActivityLog> ActivityLogs { get; set; }
    public DbSet<Permission> Permissions { get; set; }
    public DbSet<Role> Roles { get; set; }
    public DbSet<RolePermissionRelation> RolePermissionRelations { get; set; }
    public DbSet<User> Users { get; set; }
    public DbSet<UserRoleRelation> UserRoleRelations { get; set; }
    public DbSet<UserSession> UserSessions { get; set; }
    public DbSet<UserSessionHistory> UserSessionHistories { get; set; }
    public DbSet<MenuItem> MenuItems { get; set; }
    public DbSet<MenuGroup> MenuGroups { get; set; }
    public DbSet<Page> Pages { get; set; }
    public DbSet<PageAction> PageActions { get; set; }
    public DbSet<Content> Contents { get; set; }
    public DbSet<Media> Medias { get; set; }
    public DbSet<ResourceGroup> ResourceGroups { get; set; }
    public DbSet<Namespace> Namespaces { get; set; }
    public DbSet<Language> Languages { get; set; }
    public DbSet<InternalNotification> InternalNotifications { get; set; }
    public DbSet<ScheduledJob> ScheduledJobs { get; set; }
    public DbSet<JobOccurrence> JobOccurrences { get; set; }
    public DbSet<FailedOccurrence> FailedOccurrences { get; set; }
    public DbSet<JobOccurrenceLog> JobOccurrenceLogs { get; set; }
    public DbSet<Workflow> Workflows { get; set; }
    public DbSet<WorkflowRun> WorkflowRuns { get; set; }
    public DbSet<WorkflowStepRun> WorkflowStepRuns { get; set; }
    public DbSet<WorkflowApprovalToken> WorkflowApprovalTokens { get; set; }
    public DbSet<WorkflowPayload> WorkflowPayloads { get; set; }
    public DbSet<WorkflowAgentDecision> WorkflowAgentDecisions { get; set; }
    public DbSet<MetricReport> MetricReports { get; set; }
    public DbSet<FulowApiKey> ApiKeys { get; set; }
    public DbSet<FulowApiKeyPermissionRelation> ApiKeyPermissionRelations { get; set; }
    public DbSet<AppSetting> AppSettings { get; set; }
    public DbSet<ExclusionCalendar> ExclusionCalendars { get; set; }
    public DbSet<ProjectSecret> Secrets { get; set; }
    public DbSet<AiConnection> AiConnections { get; set; }
    public DbSet<AiUsage> AiUsages { get; set; }
    public DbSet<AiBudget> AiBudgets { get; set; }
    public DbSet<KnowledgeBase> KnowledgeBases { get; set; }
    public DbSet<KnowledgeDocument> KnowledgeDocuments { get; set; }
    public DbSet<KnowledgeChunk> KnowledgeChunks { get; set; }
    public DbSet<AgentMemoryMessage> AgentMemoryMessages { get; set; }
    public DbSet<AiConversation> AiConversations { get; set; }
    public DbSet<AiMemory> AiMemories { get; set; }
    public DbSet<AgentSetting> AgentSettings { get; set; }
    public DbSet<AgentWatch> AgentWatches { get; set; }
    public DbSet<AgentTask> AgentTasks { get; set; }
    public DbSet<AgentProposal> AgentProposals { get; set; }
    public DbSet<AiConversationMessage> AiConversationMessages { get; set; }
    public DbSet<AiConversationAttachment> AiConversationAttachments { get; set; }
    public DbSet<AiToolCall> AiToolCalls { get; set; }
    public DbSet<AiEvalDataset> AiEvalDatasets { get; set; }
    public DbSet<AiEvalRun> AiEvalRuns { get; set; }
    public DbSet<AiEvalResult> AiEvalResults { get; set; }
    public DbSet<WorkflowTrigger> WorkflowTriggers { get; set; }
    public DbSet<WorkflowTriggerReceipt> WorkflowTriggerReceipts { get; set; }
    public DbSet<WorkflowTriggerFiring> WorkflowTriggerFirings { get; set; }
    public DbSet<Connector> Connectors { get; set; }
    public DbSet<ConnectorConnection> ConnectorConnections { get; set; }
    public DbSet<Project> Projects { get; set; }
    public DbSet<ProjectMembership> ProjectMemberships { get; set; }
    public DbSet<IdentityProvider> IdentityProviders { get; set; }
    public DbSet<NotificationChannel> NotificationChannels { get; set; }
    public DbSet<AuditForwarder> AuditForwarders { get; set; }
    public DbSet<ImportedItem> ImportedItems { get; set; }
    public DbSet<KvEntry> KvEntries { get; set; }
    public DbSet<GitSyncConnection> GitSyncConnections { get; set; }
    public DbSet<StoredFile> StoredFiles { get; set; }
    public DbSet<FulowApp> Apps { get; set; }
    public DbSet<IssueTrackerSetting> IssueTrackerSettings { get; set; }
    public DbSet<FailureIssue> FailureIssues { get; set; }
    public DbSet<ConcurrencyLimit> ConcurrencyLimits { get; set; }
    public DbSet<HeldDispatch> HeldDispatches { get; set; }
    public DbSet<RateLimit> RateLimits { get; set; }
    public DbSet<DurableState> DurableStates { get; set; }
    public DbSet<DurableEventRecord> DurableEvents { get; set; }

#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member

    /// <summary>
    /// Name of the query filter that restricts project data to the current project.
    /// Use <c>IgnoreQueryFilters([FulowDbContext.ProjectFilterName])</c> only in code that deliberately works across projects.
    /// </summary>
    public const string ProjectFilterName = "Project";

    /// <summary>
    /// The project context of the scope this instance was leased in. Set by <see cref="FulowDbContextScopedFactory"/>.
    /// A context created directly with <c>new</c> (migrations, test setup) has none and sees every project.
    /// </summary>
    public IProjectContext ProjectContext { get; set; }

    /// <summary>
    /// Read by the project query filter on every query. Must stay an instance member so EF evaluates it per query.
    /// </summary>
    public bool ProjectFilterBypass => ProjectContext?.BypassFilter ?? true;

    /// <summary>
    /// Read by the project query filter on every query. -1 matches no row.
    /// </summary>
    public int ProjectFilterId => ProjectContext?.ProjectId ?? -1;

    /// <inheritdoc/>
    /// <remarks>
    /// MilvaDbContext runs its save logic in the bool overloads only (every other SaveChanges overload ends here),
    /// so the GUIDv7 assignment lives here too.
    /// </remarks>
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        SetGuidV7();
        ProjectSaveRules.Apply(ChangeTracker, ProjectContext);
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// MilvaDbContext runs its save logic in the bool overloads only (every other SaveChangesAsync overload ends here),
    /// so the GUIDv7 assignment lives here too.
    /// </remarks>
    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        SetGuidV7();
        ProjectSaveRules.Apply(ChangeTracker, ProjectContext);
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <inheritdoc/>
    private void SetGuidV7()
    {
        var entries = ChangeTracker.Entries().Where(e => e.State == EntityState.Added && e.Metadata.FindProperty("Id")?.ClrType == typeof(Guid));

        foreach (var entry in entries)
        {
            var idProp = entry.Property("Id");

            if ((Guid)idProp.CurrentValue! == Guid.Empty)
            {
                idProp.CurrentValue = Guid.CreateVersion7();
            }
        }
    }

    /// <inheritdoc/>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ScheduledJob>().Property(x => x.Id).ValueGeneratedNever();
        modelBuilder.Entity<JobOccurrence>().Property(x => x.Id).ValueGeneratedNever();
        modelBuilder.Entity<JobOccurrenceLog>().Property(x => x.Id).ValueGeneratedNever();
        modelBuilder.Entity<FailedOccurrence>().Property(x => x.Id).ValueGeneratedNever();
        modelBuilder.Entity<Workflow>().Property(x => x.Id).ValueGeneratedNever();
        modelBuilder.Entity<WorkflowRun>().Property(x => x.Id).ValueGeneratedNever();
        modelBuilder.Entity<WorkflowStepRun>().Property(x => x.Id).ValueGeneratedNever();
        modelBuilder.Entity<WorkflowPayload>().Property(x => x.Id).ValueGeneratedNever();
        modelBuilder.Entity<WorkflowAgentDecision>().Property(x => x.Id).ValueGeneratedNever();
        modelBuilder.Entity<WorkflowPayload>().HasOne(p => p.Run).WithMany().HasForeignKey(p => p.RunId).OnDelete(DeleteBehavior.Cascade);

        // What the engine instances claim. Small, because only runs that wait for the engine have a value.
        modelBuilder.Entity<WorkflowRun>().HasIndex(r => r.NextEvaluationAt).HasFilter("\"NextEvaluationAt\" IS NOT NULL");
        modelBuilder.Entity<WorkflowRun>().HasIndex(r => r.ParentRunId).HasFilter("\"ParentRunId\" IS NOT NULL");
        modelBuilder.Entity<MetricReport>().Property(x => x.Id).ValueGeneratedNever();
        modelBuilder.Entity<ExclusionCalendar>().Property(x => x.Id).ValueGeneratedNever();

        modelBuilder.Entity<WorkflowTrigger>().Property(x => x.Id).ValueGeneratedNever();
        modelBuilder.Entity<WorkflowTrigger>().HasOne<Workflow>().WithMany().HasForeignKey(t => t.WorkflowId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<WorkflowTriggerReceipt>().HasOne<WorkflowTrigger>().WithMany().HasForeignKey(r => r.TriggerId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<WorkflowTriggerFiring>().HasOne<WorkflowTrigger>().WithMany().HasForeignKey(r => r.TriggerId).OnDelete(DeleteBehavior.Cascade);

        ConfigureExecutionGate(modelBuilder);

        base.OnModelCreating(modelBuilder);

        ConfigureProjects(modelBuilder);
    }

    /// <summary>
    /// Concurrency keys, groups and held runs (P6). The partial indexes cover only active runs that use the gate, so they
    /// stay small however long the history grows.
    /// </summary>
    private static void ConfigureExecutionGate(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ConcurrencyLimit>().Property(x => x.Id).ValueGeneratedNever();
        modelBuilder.Entity<ConcurrencyLimit>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<HeldDispatch>().Property(x => x.OccurrenceId).ValueGeneratedNever();
        modelBuilder.Entity<RateLimit>().Property(x => x.Id).ValueGeneratedNever();
        modelBuilder.Entity<RateLimit>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<DurableState>().Property(x => x.OccurrenceId).ValueGeneratedNever();
        modelBuilder.Entity<DurableState>().HasOne<JobOccurrence>().WithMany().HasForeignKey(e => e.OccurrenceId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<DurableEventRecord>().Property(x => x.Id).ValueGeneratedNever();
        modelBuilder.Entity<DurableEventRecord>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<JobOccurrence>().HasIndex(o => o.ConcurrencyScope).HasDatabaseName("IX_JobOccurrences_ActiveConcurrencyScope").HasFilter("\"ConcurrencyScope\" IS NOT NULL AND \"Status\" IN (0, 1)").IsCreatedConcurrently();
        modelBuilder.Entity<JobOccurrence>().HasIndex(o => o.ConcurrencyGroup).HasDatabaseName("IX_JobOccurrences_ActiveConcurrencyGroup").HasFilter("\"ConcurrencyGroup\" IS NOT NULL AND \"Status\" IN (0, 1)").IsCreatedConcurrently();
        // The index below is filtered, so it does not cover the foreign key: keep the plain one EF would otherwise drop.
        modelBuilder.Entity<WorkflowRun>().HasIndex(r => r.WorkflowId).HasDatabaseName("IX_WorkflowRuns_WorkflowId");
        modelBuilder.Entity<WorkflowRun>().HasIndex(r => new { r.WorkflowId, r.ConcurrencyKey }).HasDatabaseName("IX_WorkflowRuns_RunningConcurrencyKey").HasFilter("\"ConcurrencyKey\" IS NOT NULL AND \"Status\" = 1").IsCreatedConcurrently();
    }

    /// <summary>
    /// Project foreign keys, indexes and the project query filter. See docs/githubdocs/PROJECTS-DESIGN.md.
    /// </summary>
    private void ConfigureProjects(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ProjectMembership>().HasOne(m => m.Project).WithMany(p => p.Memberships).HasForeignKey(m => m.ProjectId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ProjectMembership>().HasOne(m => m.User).WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ProjectMembership>().HasOne(m => m.Role).WithMany().HasForeignKey(m => m.RoleId).OnDelete(DeleteBehavior.Cascade);

        // Restrict: a project that still owns data cannot be deleted by accident.
        // JobOccurrences, JobOccurrenceLogs and WorkflowRuns have the same foreign key, but it is created by the
        // AddProjects migration in SQL and left out of the model: EF would otherwise add an index on ProjectId alone to
        // the three largest tables, which costs every insert while all rows hold the same value.
        modelBuilder.Entity<ScheduledJob>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<FailedOccurrence>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Workflow>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<MetricReport>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ExclusionCalendar>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ProjectSecret>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<AiConnection>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<AiUsage>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<AiBudget>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<KnowledgeBase>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        // An app is only a page over the project's workflows; it goes with the project.
        modelBuilder.Entity<FulowApp>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<KnowledgeDocument>().HasOne<KnowledgeBase>().WithMany().HasForeignKey(e => e.KnowledgeBaseId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<KnowledgeChunk>().HasOne<KnowledgeDocument>().WithMany().HasForeignKey(e => e.DocumentId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<AgentMemoryMessage>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<AiConversation>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<AiConversation>().HasOne<User>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<AiMemory>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<AiMemory>().HasOne<User>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<AgentSetting>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<AgentSetting>().HasIndex(e => e.ProjectId).IsUnique();
        modelBuilder.Entity<AgentWatch>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<AgentTask>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<AgentProposal>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<AgentProposal>().HasOne<AgentTask>().WithMany().HasForeignKey(e => e.TaskId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<AiConversationMessage>().HasOne<AiConversation>().WithMany().HasForeignKey(e => e.ConversationId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<AiToolCall>().HasOne<AiConversation>().WithMany().HasForeignKey(e => e.ConversationId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<AiConversationAttachment>().HasOne<AiConversation>().WithMany().HasForeignKey(e => e.ConversationId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<AiEvalDataset>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<AiEvalRun>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<AiEvalRun>().HasOne<AiEvalDataset>().WithMany().HasForeignKey(e => e.DatasetId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<AiEvalResult>().HasOne<AiEvalRun>().WithMany().HasForeignKey(e => e.RunId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<WorkflowTrigger>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Connector>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ConnectorConnection>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ImportedItem>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<KvEntry>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<GitSyncConnection>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<IssueTrackerSetting>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<IssueTrackerSetting>().HasOne<ConnectorConnection>().WithMany().HasForeignKey(e => e.ConnectionId).OnDelete(DeleteBehavior.Restrict);
        // A failure that is deleted takes its issue link along; the issue stays in Jira.
        modelBuilder.Entity<FailureIssue>().HasOne<FailedOccurrence>().WithMany().HasForeignKey(e => e.FailedOccurrenceId).OnDelete(DeleteBehavior.Cascade);
        // No project foreign key on purpose: deleting a project expires its files, and the file retention service removes
        // the rows together with their objects in the store afterwards.
        modelBuilder.Entity<StoredFile>().Property(x => x.Id).ValueGeneratedNever();
        modelBuilder.Entity<FulowApiKey>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        // Unique per project, so that a taken name tells nothing about another project. Two global channels cannot share one.
        modelBuilder.Entity<NotificationChannel>().HasIndex(e => new { e.ProjectId, e.NormalizedName }).IsUnique().AreNullsDistinct(false);
        modelBuilder.Entity<NotificationChannel>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ActivityLog>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.SetNull);
        // The tamper-evident chain: its order, and the rows still waiting for the sealer.
        modelBuilder.Entity<ActivityLog>().HasIndex(e => e.ChainIndex).IsUnique().HasFilter("\"ChainIndex\" IS NOT NULL");
        modelBuilder.Entity<ActivityLog>().HasIndex(e => e.Id).HasDatabaseName("IX_ActivityLogs_Unsealed").HasFilter("\"ChainIndex\" IS NULL");

        // List screens of the smaller tables. The large tables (occurrences, logs, runs) get project-leading indexes
        // when projects are enabled by default: until then the filter is bypassed and those indexes would only
        // slow down writes.
        modelBuilder.Entity<ScheduledJob>().HasIndex(e => new { e.ProjectId, e.IsActive });
        // The jobs of the inline steps of a workflow.
        modelBuilder.Entity<ScheduledJob>().HasIndex(e => e.OwnerWorkflowId).HasFilter("\"OwnerWorkflowId\" IS NOT NULL");
        modelBuilder.Entity<Workflow>().HasIndex(e => new { e.ProjectId, e.IsActive });
        modelBuilder.Entity<FailedOccurrence>().HasIndex(e => new { e.ProjectId, e.Resolved, e.FailedAt }).IsDescending(false, false, true).IsCreatedConcurrently();
        modelBuilder.Entity<MetricReport>().HasIndex(e => new { e.ProjectId, e.MetricType, e.GeneratedAt }).IsDescending(false, false, true);
        modelBuilder.Entity<ActivityLog>().HasIndex(e => new { e.ProjectId, e.ActivityDate }).IsDescending(false, true).IsCreatedConcurrently();

        foreach (var entityType in modelBuilder.Model.GetEntityTypes().Where(t => !t.IsOwned()).ToList())
        {
            if (typeof(IProjectScoped).IsAssignableFrom(entityType.ClrType))
                modelBuilder.Entity(entityType.ClrType).HasQueryFilter(ProjectFilterName, BuildProjectFilter(entityType.ClrType, nullable: false));
            else if (typeof(IOptionalProjectScoped).IsAssignableFrom(entityType.ClrType))
                modelBuilder.Entity(entityType.ClrType).HasQueryFilter(ProjectFilterName, BuildProjectFilter(entityType.ClrType, nullable: true));
        }
    }

    /// <summary>
    /// Builds <c>e => ProjectFilterBypass || e.ProjectId == ProjectFilterId</c> for <paramref name="clrType"/>.
    /// The context members are referenced through a constant of this instance, which is how EF recognises them as
    /// per-query parameters rather than values baked into the cached model.
    /// </summary>
    private LambdaExpression BuildProjectFilter(Type clrType, bool nullable)
    {
        var entity = Expression.Parameter(clrType, "e");
        var context = Expression.Constant(this);
        var bypass = Expression.Property(context, nameof(ProjectFilterBypass));
        Expression projectId = Expression.Property(context, nameof(ProjectFilterId));
        Expression entityProjectId = Expression.Property(entity, nameof(IProjectScoped.ProjectId));

        if (nullable)
            projectId = Expression.Convert(projectId, typeof(int?));

        return Expression.Lambda(Expression.OrElse(bypass, Expression.Equal(entityProjectId, projectId)), entity);
    }
}