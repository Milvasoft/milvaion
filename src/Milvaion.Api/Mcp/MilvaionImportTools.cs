using MediatR;
using Milvaion.Application.Features.Imports;
using Milvaion.Application.Importing;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using System.ComponentModel;

namespace Milvaion.Api.Mcp;

/// <summary>
/// MCP tools that import jobs and workflows from other schedulers and workflow tools.
/// </summary>
/// <remarks>
/// They send the same MediatR requests as the REST API. The files are read, never run; credentials in them become
/// secret references and are never returned.
/// </remarks>
[McpServerToolType]
public class MilvaionImportTools(IMediator mediator, McpPermissionGuard guard)
{
    private const string _sources = "n8n (workflow JSON export), kestra (flow YAML), crontab (a crontab file), kubernetes (CronJob YAML or kubectl JSON), hangfire (recurring jobs from the Hash table as CSV or JSON), quartz (quartz_jobs.xml or QRTZ_* table exports named after the table) or temporal (temporal schedule list/describe --output json)";

    /// <summary>
    /// Plans an import.
    /// </summary>
    [McpServerTool(Name = "plan_import", ReadOnly = true)]
    [Description("Reads exports of another scheduler or workflow tool and returns the plan of importing them into the current project: every job and workflow as converted, needs attention (created disabled, with what to finish) or unsupported (with why), whether apply would create, update or skip it, and the secrets to create. Changes nothing. Show the plan to the user before apply_import.")]
    public async Task<object> PlanImportAsync(
        [Description("Source tool: " + _sources + ".")] string source,
        [Description("The files, each { name, content } with the text of the file.")] List<ImportFile> files,
        [Description("Optional worker id for HTTP jobs; default: the registered HTTP worker.")] string httpWorkerId = null,
        [Description("Optional worker id for command jobs; default: the registered Command worker.")] string commandWorkerId = null,
        [Description("Optional worker id that will run ported Hangfire, Quartz and Temporal jobs.")] string targetWorkerId = null,
        [Description("Optional IANA time zone for schedules that name none, e.g. Europe/Istanbul. Default UTC.")] string timeZoneId = null,
        CancellationToken cancellationToken = default)
    {
        guard.Require(PermissionCatalog.ImportManagement.Plan);

        var response = await mediator.Send(new PlanImportCommand
        {
            Source = Source(source),
            Files = files ?? [],
            Options = new ImportOptions { HttpWorkerId = httpWorkerId, CommandWorkerId = commandWorkerId, TargetWorkerId = targetWorkerId, TimeZoneId = timeZoneId },
        }, cancellationToken);

        if (!response.IsSuccess)
            throw new McpException(response.Messages?.FirstOrDefault()?.Message ?? "The import could not be planned.");

        return response.Data;
    }

    /// <summary>
    /// Applies an import.
    /// </summary>
    [McpServerTool(Name = "apply_import", Destructive = false)]
    [Description("Creates the selected items of an import in the current project, in one transaction, after planning it again. Items an earlier import created are updated or left alone, never duplicated. Items that need attention are created disabled. Returns what was created, the secrets to create, and the addresses of new webhook triggers (shown once). Confirm the plan with the user first.")]
    public async Task<object> ApplyImportAsync(
        [Description("Source tool: " + _sources + ".")] string source,
        [Description("The same files as for plan_import.")] List<ImportFile> files,
        [Description("Keys of the plan items to create (item.key from plan_import); all when empty.")] List<string> keys = null,
        [Description("Optional worker id for HTTP jobs.")] string httpWorkerId = null,
        [Description("Optional worker id for command jobs.")] string commandWorkerId = null,
        [Description("Optional worker id that will run ported Hangfire, Quartz and Temporal jobs.")] string targetWorkerId = null,
        [Description("Optional IANA time zone for schedules that name none.")] string timeZoneId = null,
        CancellationToken cancellationToken = default)
    {
        guard.Require(PermissionCatalog.ImportManagement.Apply);

        var response = await mediator.Send(new ApplyImportCommand
        {
            Source = Source(source),
            Files = files ?? [],
            Keys = keys ?? [],
            Options = new ImportOptions { HttpWorkerId = httpWorkerId, CommandWorkerId = commandWorkerId, TargetWorkerId = targetWorkerId, TimeZoneId = timeZoneId },
        }, cancellationToken);

        if (!response.IsSuccess)
            throw new McpException(response.Messages?.FirstOrDefault()?.Message ?? "The import could not be applied.");

        return response.Data;
    }

    private static ImportSource Source(string source)
    {
        var normalized = (source ?? string.Empty).Trim().Replace("-", string.Empty).Replace("_", string.Empty);

        return normalized.ToLowerInvariant() switch
        {
            "k8s" or "kubernetes" or "cronjob" or "kubernetescronjob" => ImportSource.Kubernetes,
            "cron" or "crontab" => ImportSource.Crontab,
            "quartznet" or "quartz" => ImportSource.Quartz,
            _ when Enum.TryParse<ImportSource>(normalized, ignoreCase: true, out var parsed) => parsed,
            _ => throw new McpException($"'{source}' is not a source to import from. Use one of: n8n, kestra, crontab, kubernetes, hangfire, quartz, temporal.")
        };
    }
}
