using Cronos;
using Milvasoft.BulkExtensions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Fulow.Application.Features.Workflows;
using Fulow.Application.Features.Workflows.TriggerWorkflow;
using Fulow.Application.Interfaces;
using Fulow.Application.Interfaces.Messaging;
using Fulow.Application.Interfaces.Coordination;
using Fulow.Application.Interfaces.Secrets;
using Fulow.Application.Interfaces.Workflows;
using Fulow.Application.Dtos.AlertingDtos;
using Fulow.Application.Execution;
using Fulow.Application.Utils.Scheduling;
using Fulow.Application.Workflows;
using Fulow.Infrastructure.BackgroundServices.Base;
using Fulow.Infrastructure.Persistence;
using Fulow.Infrastructure.Persistence.Context;
using Fulow.Infrastructure.Services.Workflows;
using Fulow.Infrastructure.Services.Redis;
using Fulow.Infrastructure.Telemetry;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Helpers;
using Milvasoft.Fulow.Sdk.Utils;
using System.Text.Json.Nodes;

namespace Fulow.Infrastructure.BackgroundServices;

/// <content>
/// Starting the runs of workflows with a schedule.
/// </content>
public partial class WorkflowEngineService
{
    /// <summary>
    /// Checks all active workflows with a cron expression and triggers a run if the schedule is due.
    /// </summary>
    private async Task CheckCronWorkflowsAsync(CancellationToken cancellationToken)
    {
        await using var scope = _serviceProvider.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FulowDbContext>();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var projectContext = scope.ServiceProvider.GetRequiredService<IProjectContext>();

        var now = DateTime.UtcNow;

        var cronWorkflows = await dbContext.Workflows.AsNoTracking()
                                                     .Where(w => w.IsActive && w.CronExpression != null)
                                                     // The schedules of archived projects are paused.
                                                     .Where(w => !dbContext.Projects.Any(p => p.Id == w.ProjectId && p.ArchivedAt != null))
                                                     .Select(Workflow.Projections.CheckCron)
                                                     .ToListAsync(cancellationToken);

        foreach (var workflow in cronWorkflows)
        {
            try
            {
                var cronExpr = CronExpression.Parse(workflow.CronExpression, CronFormat.IncludeSeconds);

                // Use last scheduled run time as the base; fall back to slightly before now to catch first-ever runs
                var fromTime = workflow.LastScheduledRunAt ?? now.AddSeconds(-_options.PollingIntervalSeconds * 2);

                var zone = ZonedCron.ResolveTimeZone(workflow.TimeZoneId);
                var nextOccurrence = ZonedCron.GetNextOccurrence(cronExpr, fromTime, zone);

                if (nextOccurrence.HasValue && nextOccurrence.Value <= now)
                {
                    // The slot, not the clock: recording "now" shifts the base of the next calculation on short periods.
                    // The newest elapsed slot, so that catching up after downtime fires once rather than slot by slot.
                    var slot = ZonedCron.GetOccurrences(cronExpr, nextOccurrence.Value, now, zone).Last();

                    // Claim the slot before triggering. If recording the slot failed after the trigger, every later pass
                    // would see the old base and trigger again; claimed first, a failed trigger misses one slot instead.
                    var claimed = await dbContext.Workflows.Where(w => w.Id == workflow.Id && (w.LastScheduledRunAt == null || w.LastScheduledRunAt < slot))
                                                           .ExecuteUpdateAsync(s => s.SetProperty(w => w.LastScheduledRunAt, (DateTime?)slot), cancellationToken);

                    if (claimed == 0)
                        continue;

                    var command = new TriggerWorkflowCommand
                    {
                        WorkflowId = workflow.Id,
                        Reason = "Cron schedule",
                        FromSchedule = true,
                        Input = workflow.ScheduleInput == null ? null : JsonNode.Parse(workflow.ScheduleInput),
                        ShouldLogActivity = false,
                    };

                    // The trigger handler is a request handler: run it in the workflow's project so the run lands there.
                    using (projectContext.EnterProjectScope(workflow.ProjectId))
                    {
                        var response = await mediator.Send(command, cancellationToken);

                        if (!response.IsSuccess)
                        {
                            _logger.Error("Workflow {WorkflowId} could not be triggered by its schedule: {Error}", workflow.Id, response.Messages?.FirstOrDefault()?.Message);
                            continue;
                        }
                    }

                    _logger.Debug("Workflow {WorkflowId} triggered by cron schedule ({CronExpression})", workflow.Id, workflow.CronExpression);
                }
            }
            catch (Exception ex)
            {
                _metrics.RecordServiceError(ServiceName, "Cron_Schedule_Check_Failed");
                _logger.Error(ex, "Error checking cron schedule for workflow {WorkflowId}", workflow.Id);
            }
        }
    }
}
