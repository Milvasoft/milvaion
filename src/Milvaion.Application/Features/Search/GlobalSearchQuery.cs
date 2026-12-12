using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Interfaces.Coordination;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Models;
using System.Globalization;
using System.Linq.Expressions;

namespace Milvaion.Application.Features.Search;

/// <summary>
/// One record found by the global search.
/// </summary>
public class SearchHitDto
{
    /// <summary>
    /// The kind of the record: job, workflow, worker, trigger, aiConnection, connector or knowledgeBase.
    /// </summary>
    public string Type { get; set; }

    /// <summary>
    /// The id of the record.
    /// </summary>
    public string Id { get; set; }

    /// <summary>
    /// The name of the record.
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// A short second line: what the record belongs to or does.
    /// </summary>
    public string Subtitle { get; set; }

    /// <summary>
    /// The dashboard path that opens the record.
    /// </summary>
    public string Url { get; set; }
}

/// <summary>
/// Searches the records of the current project by name: jobs, workflows, workers, triggers, AI connections, app
/// connections and knowledge bases. Only the kinds the caller may list are searched.
/// </summary>
public record GlobalSearchQuery : IQuery<List<SearchHitDto>>
{
    /// <summary>
    /// The text to look for. Shorter than two characters finds nothing.
    /// </summary>
    public string Term { get; set; }

    /// <summary>
    /// The most hits of each kind, 1 to 10. Defaults to 5.
    /// </summary>
    public int? Limit { get; set; }
}

/// <summary>
/// The kinds of the global search, the permission that lists each, and the rules shared by the handler and its tests.
/// </summary>
public static class GlobalSearch
{
    /// <summary>
    /// The fewest characters a search needs.
    /// </summary>
    public const int MinTermLength = 2;

    /// <summary>
    /// The most characters of a search term that are used.
    /// </summary>
    public const int MaxTermLength = 100;

    /// <summary>
    /// Hits of each kind when the request does not say.
    /// </summary>
    public const int DefaultLimit = 5;

    /// <summary>
    /// The most hits of each kind a request may ask for.
    /// </summary>
    public const int MaxLimit = 10;

    /// <summary>
    /// Kind names, as the dashboard reads them.
    /// </summary>
    public static class Types
    {
        /// <summary>Scheduled job.</summary>
        public const string Job = "job";
        /// <summary>Workflow.</summary>
        public const string Workflow = "workflow";
        /// <summary>Worker.</summary>
        public const string Worker = "worker";
        /// <summary>Workflow trigger.</summary>
        public const string Trigger = "trigger";
        /// <summary>AI connection.</summary>
        public const string AiConnection = "aiConnection";
        /// <summary>App connection.</summary>
        public const string Connector = "connector";
        /// <summary>Knowledge base.</summary>
        public const string KnowledgeBase = "knowledgeBase";
    }

    /// <summary>
    /// The permission that lists each kind.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Permissions = new Dictionary<string, string>
    {
        [Types.Job] = PermissionCatalog.ScheduledJobManagement.List,
        [Types.Workflow] = PermissionCatalog.WorkflowManagement.List,
        [Types.Worker] = PermissionCatalog.WorkerManagement.List,
        [Types.Trigger] = PermissionCatalog.WorkflowManagement.List,
        [Types.AiConnection] = PermissionCatalog.AiConnectionManagement.List,
        [Types.Connector] = PermissionCatalog.ConnectorManagement.List,
        [Types.KnowledgeBase] = PermissionCatalog.KnowledgeBaseManagement.List,
    };

    /// <summary>
    /// The term to search for, trimmed and cut to <see cref="MaxTermLength"/>, or null when it is too short.
    /// </summary>
    public static string NormalizeTerm(string term)
    {
        term = term?.Trim();

        if (string.IsNullOrEmpty(term) || term.Length < MinTermLength)
            return null;

        return term.Length > MaxTermLength ? term[..MaxTermLength] : term;
    }

    /// <summary>
    /// The hits of each kind, kept between 1 and <see cref="MaxLimit"/>.
    /// </summary>
    public static int NormalizeLimit(int? limit) => Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);

    /// <summary>
    /// The kinds the caller may search: all for a super admin, otherwise those whose list permission it holds.
    /// </summary>
    public static List<string> AllowedTypes(Func<string, bool> isInRole)
    {
        if (isInRole(PermissionCatalog.App.SuperAdmin))
            return [.. Permissions.Keys];

        return [.. Permissions.Where(p => isInRole(p.Value)).Select(p => p.Key)];
    }

    /// <summary>
    /// Workers whose id or name contains <paramref name="term"/>, those starting with it first.
    /// </summary>
    public static List<SearchHitDto> MatchWorkers(IEnumerable<CachedWorker> workers, string term, int limit)
    {
        var compare = CultureInfo.InvariantCulture.CompareInfo;
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

        bool Contains(string value) => value != null && compare.IndexOf(value, term, options) >= 0;
        bool Starts(string value) => value != null && compare.IsPrefix(value, term, options);

        return [.. (workers ?? [])
            .Where(w => w != null && (Contains(w.DisplayName) || Contains(w.WorkerId)))
            .OrderByDescending(w => Starts(w.DisplayName) || Starts(w.WorkerId))
            .ThenBy(w => w.DisplayName ?? w.WorkerId, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(w => new SearchHitDto
            {
                Type = Types.Worker,
                Id = w.WorkerId,
                Name = string.IsNullOrWhiteSpace(w.DisplayName) ? w.WorkerId : w.DisplayName,
                Subtitle = string.IsNullOrWhiteSpace(w.DisplayName) ? null : w.WorkerId,
                Url = "/workers/" + Uri.EscapeDataString(w.WorkerId ?? string.Empty)
            })];
    }

    /// <summary>
    /// Cuts a text to one short line for the second line of a hit.
    /// </summary>
    public static string Shorten(string text, int max = 80)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var line = text.ReplaceLineEndings(" ").Trim();

        return line.Length <= max ? line : line[..(max - 1)].TrimEnd() + "…";
    }
}

/// <summary>
/// Handles the global search.
/// </summary>
public class GlobalSearchQueryHandler(IMilvaionDbContextAccessor dbContextAccessor,
                                      IHttpContextAccessor httpContextAccessor,
                                      IWorkerStore workerStore = null) : IInterceptable, IQueryHandler<GlobalSearchQuery, List<SearchHitDto>>
{
    /// <inheritdoc/>
    public async Task<Response<List<SearchHitDto>>> Handle(GlobalSearchQuery request, CancellationToken cancellationToken)
    {
        var term = GlobalSearch.NormalizeTerm(request.Term);

        if (term == null)
            return Response<List<SearchHitDto>>.Success([]);

        var user = httpContextAccessor.HttpContext?.User;
        var allowed = GlobalSearch.AllowedTypes(role => user?.IsInRole(role) == true);
        var limit = GlobalSearch.NormalizeLimit(request.Limit);
        var contains = term.ToContainsPattern();
        var prefix = contains[1..];
        var escape = MilvaionExtensions.LikeEscapeCharacter;
        var db = dbContextAccessor.GetDbContext();
        var hits = new List<SearchHitDto>();

        // One query per kind on the same context, in the order the dashboard shows them. The project filter of the
        // context keeps every query in the current project.
        if (allowed.Contains(GlobalSearch.Types.Workflow))
        {
            hits.AddRange((await Find(db.Set<Workflow>(), w => w.Name, contains, prefix, escape, limit)
                .Select(w => new { w.Id, w.Name, w.Description })
                .ToListAsync(cancellationToken))
                .Select(w => new SearchHitDto { Type = GlobalSearch.Types.Workflow, Id = w.Id.ToString(), Name = w.Name, Subtitle = GlobalSearch.Shorten(w.Description), Url = $"/workflows/{w.Id}" }));
        }

        if (allowed.Contains(GlobalSearch.Types.Job))
        {
            // Jobs a workflow owns are its steps, not jobs of their own: the job list hides them too.
            hits.AddRange((await Find(db.Set<ScheduledJob>().Where(j => j.OwnerWorkflowId == null), j => j.DisplayName, contains, prefix, escape, limit)
                .Select(j => new { j.Id, j.DisplayName, j.JobNameInWorker, j.WorkerId })
                .ToListAsync(cancellationToken))
                .Select(j => new SearchHitDto { Type = GlobalSearch.Types.Job, Id = j.Id.ToString(), Name = j.DisplayName, Subtitle = JobSubtitle(j.JobNameInWorker, j.WorkerId), Url = $"/jobs/{j.Id}" }));
        }

        if (allowed.Contains(GlobalSearch.Types.Trigger))
        {
            var workflows = db.Set<Workflow>();

            hits.AddRange((await Find(db.Set<WorkflowTrigger>(), t => t.Name, contains, prefix, escape, limit)
                .Select(t => new { t.Id, t.Name, t.Kind, t.WorkflowId, WorkflowName = workflows.Where(w => w.Id == t.WorkflowId).Select(w => w.Name).FirstOrDefault() })
                .ToListAsync(cancellationToken))
                .Select(t => new SearchHitDto { Type = GlobalSearch.Types.Trigger, Id = t.Id.ToString(), Name = t.Name, Subtitle = string.IsNullOrEmpty(t.WorkflowName) ? t.Kind.ToString() : $"{t.Kind} · {t.WorkflowName}", Url = $"/workflows/{t.WorkflowId}?tab=triggers" }));
        }

        if (allowed.Contains(GlobalSearch.Types.Worker) && workerStore != null)
        {
            try
            {
                hits.AddRange(GlobalSearch.MatchWorkers(await workerStore.GetAllWorkersAsync(cancellationToken), term, limit));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The worker store lives outside the database; a search still answers with the other kinds without it.
            }
        }

        if (allowed.Contains(GlobalSearch.Types.AiConnection))
        {
            hits.AddRange((await Find(db.Set<AiConnection>(), c => c.Name, contains, prefix, escape, limit)
                .Select(c => new { c.Id, c.Name, c.Provider, c.DefaultModel })
                .ToListAsync(cancellationToken))
                .Select(c => new SearchHitDto { Type = GlobalSearch.Types.AiConnection, Id = c.Id.ToString(), Name = c.Name, Subtitle = string.IsNullOrEmpty(c.DefaultModel) ? c.Provider.ToString() : $"{c.Provider} · {c.DefaultModel}", Url = $"/settings/ai-connections?edit={c.Id}" }));
        }

        if (allowed.Contains(GlobalSearch.Types.Connector))
        {
            hits.AddRange((await Find(db.Set<ConnectorConnection>(), c => c.Name, contains, prefix, escape, limit)
                .Select(c => new { c.Id, c.Name, c.ConnectorKey, c.AccountName })
                .ToListAsync(cancellationToken))
                .Select(c => new SearchHitDto { Type = GlobalSearch.Types.Connector, Id = c.Id.ToString(), Name = c.Name, Subtitle = string.IsNullOrEmpty(c.AccountName) ? c.ConnectorKey : $"{c.ConnectorKey} · {c.AccountName}", Url = $"/settings/connectors?edit={c.Id}" }));
        }

        if (allowed.Contains(GlobalSearch.Types.KnowledgeBase))
        {
            hits.AddRange((await Find(db.Set<KnowledgeBase>(), k => k.Name, contains, prefix, escape, limit)
                .Select(k => new { k.Id, k.Name, k.Description })
                .ToListAsync(cancellationToken))
                .Select(k => new SearchHitDto { Type = GlobalSearch.Types.KnowledgeBase, Id = k.Id.ToString(), Name = k.Name, Subtitle = GlobalSearch.Shorten(k.Description), Url = $"/settings/knowledge-bases?open={k.Id}" }));
        }

        return Response<List<SearchHitDto>>.Success(hits);
    }

    /// <summary>
    /// The records whose name contains the term, those starting with it first, then by name.
    /// </summary>
    private static IQueryable<T> Find<T>(IQueryable<T> source, Expression<Func<T, string>> name, string contains, string prefix, string escape, int limit) where T : class
    {
        var parameter = name.Parameters[0];
        var like = typeof(NpgsqlDbFunctionsExtensions).GetMethod(nameof(NpgsqlDbFunctionsExtensions.ILike), [typeof(DbFunctions), typeof(string), typeof(string), typeof(string)]);
        var functions = Expression.Constant(EF.Functions);

        // The patterns are read from an object, not inlined, so the database gets them as parameters.
        var patterns = Expression.Constant(new SearchPatterns { Contains = contains, Prefix = prefix, Escape = escape });

        Expression ILike(string field) => Expression.Call(like, functions, name.Body, Expression.Field(patterns, field), Expression.Field(patterns, nameof(SearchPatterns.Escape)));

        var matches = Expression.Lambda<Func<T, bool>>(ILike(nameof(SearchPatterns.Contains)), parameter);
        var starts = Expression.Lambda<Func<T, bool>>(ILike(nameof(SearchPatterns.Prefix)), parameter);

        return source.AsNoTracking()
                     .Where(matches)
                     .OrderByDescending(starts)
                     .ThenBy(name)
                     .Take(limit);
    }

    private sealed class SearchPatterns
    {
#pragma warning disable S1104 // Read by the query as parameters.
        public string Contains;
        public string Prefix;
        public string Escape;
#pragma warning restore S1104
    }

    private static string JobSubtitle(string jobName, string workerId)
        => string.IsNullOrEmpty(jobName) ? workerId : string.IsNullOrEmpty(workerId) ? jobName : $"{jobName} · {workerId}";
}
