using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Ai;
using Milvaion.Application.Dtos.AlertingDtos;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Ai;
using Milvaion.Application.Interfaces.RabbitMQ;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Infrastructure.Services.Ai;
using Milvaion.IntegrationTests.ControllersTests;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using System.Text.Json;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.BackgroundServices;

/// <summary>
/// Budgets against recorded usage. Every test uses a project of its own, so other tests' usage does not count.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class AiBudgetTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : BackgroundServiceTestBase(factory, output)
{
    private sealed class RecordingNotifier : IAlertNotifier
    {
        public List<AlertPayload> Sent { get; } = [];

        public Task<AlertResult> SendAsync(AlertType alertType, AlertPayload payload, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public void SendFireAndForget(AlertType alertType, AlertPayload payload) => Sent.Add(payload);
        public bool IsAlertEnabled(AlertType alertType) => true;
        public IReadOnlyList<string> GetRoutesForAlert(AlertType alertType) => [];
    }

    private async Task<int> SeedProjectAsync()
    {
        var db = GetDbContext();
        var project = new Project { Slug = $"p{Guid.NewGuid():N}"[..20], Name = "Budget", CreationDate = DateTime.UtcNow, CreatorUserName = "test" };

        db.Projects.Add(project);
        await db.SaveChangesAsync();

        return project.Id;
    }

    private async Task SeedAsync(int projectId, decimal limit, AiBudgetAction action, decimal? cost, Guid? budgetWorkflowId = null, Guid? usageWorkflowId = null, DateTime? at = null)
    {
        var db = GetDbContext();

        db.AiBudgets.Add(new AiBudget { Id = Guid.CreateVersion7(), ProjectId = projectId, Name = "cap", Limit = limit, Action = action, Period = AiBudgetPeriod.Monthly, WorkflowId = budgetWorkflowId });
        db.AiUsages.Add(new AiUsage { Id = Guid.CreateVersion7(), ProjectId = projectId, CreatedAt = at ?? DateTime.UtcNow, Cost = cost, WorkflowId = usageWorkflowId });

        await db.SaveChangesAsync();
    }

    private IAiBudgetGuard Guard => _serviceProvider.GetRequiredService<IAiBudgetGuard>();

    [Fact]
    public async Task Stop_ShouldRefuseOnceTheLimitIsReached()
    {
        await InitializeAsync();

        var reached = await SeedProjectAsync();
        var below = await SeedProjectAsync();
        var lastMonth = await SeedProjectAsync();

        await SeedAsync(reached, 5m, AiBudgetAction.Stop, 5m);
        await SeedAsync(below, 5m, AiBudgetAction.Stop, 4.99m);
        await SeedAsync(lastMonth, 5m, AiBudgetAction.Stop, 50m, at: DateTime.UtcNow.AddMonths(-1).AddDays(-1));

        var act = () => Guard.EnsureAllowedAsync(reached, null, hasPrices: true);

        (await act.Should().ThrowAsync<AiBudgetException>()).WithMessage("*'cap'*5 of 5*");
        await Guard.EnsureAllowedAsync(below, null, hasPrices: true);
        await Guard.EnsureAllowedAsync(lastMonth, null, hasPrices: true);
    }

    [Fact]
    public async Task Stop_ShouldRefuseACallWhoseCostCannotBeKnown()
    {
        await InitializeAsync();

        var stop = await SeedProjectAsync();
        var warn = await SeedProjectAsync();

        await SeedAsync(stop, 5m, AiBudgetAction.Stop, null);
        await SeedAsync(warn, 5m, AiBudgetAction.Warn, 50m);

        var act = () => Guard.EnsureAllowedAsync(stop, null, hasPrices: false);

        await act.Should().ThrowAsync<AiBudgetException>();
        await Guard.EnsureAllowedAsync(stop, null, hasPrices: true);
        await Guard.EnsureAllowedAsync(warn, null, hasPrices: false);
    }

    [Fact]
    public async Task WorkflowBudget_ShouldCountAndStopThatWorkflowOnly()
    {
        await InitializeAsync();

        var projectId = await SeedProjectAsync();
        var workflowId = Guid.CreateVersion7();

        await SeedAsync(projectId, 5m, AiBudgetAction.Stop, 6m, budgetWorkflowId: workflowId, usageWorkflowId: workflowId);

        var act = () => Guard.EnsureAllowedAsync(projectId, workflowId, hasPrices: true);

        await act.Should().ThrowAsync<AiBudgetException>();
        await Guard.EnsureAllowedAsync(projectId, Guid.CreateVersion7(), hasPrices: true);
        await Guard.EnsureAllowedAsync(projectId, null, hasPrices: true);
    }

    [Fact]
    public async Task Alert_ShouldBeSentOncePerPeriod()
    {
        await InitializeAsync();

        var projectId = await SeedProjectAsync();

        await SeedAsync(projectId, 5m, AiBudgetAction.Warn, 6m);

        var notifier = new RecordingNotifier();
        var guard = new AiBudgetGuard(_serviceProvider.GetRequiredService<IServiceScopeFactory>(), notifier);

        await guard.AlertReachedAsync(projectId, null);
        await guard.AlertReachedAsync(projectId, null);

        var alert = notifier.Sent.Should().ContainSingle().Subject;

        alert.Message.Should().Contain("cap");
        alert.ProjectId.Should().Be(projectId, "the alert goes to the channels of the project of the budget");
    }

    [Fact]
    public async Task Publish_WithAUsedUpBudget_ShouldPublishNothing()
    {
        await InitializeAsync();

        var projectId = await SeedProjectAsync();

        await SeedAsync(projectId, 5m, AiBudgetAction.Stop, 5m);

        var job = await SeedScheduledJobAsync(AiJobConnection.JobName, workerId: $"w{Guid.NewGuid():N}");
        var occurrence = await SeedJobOccurrenceAsync(job.Id, job.JobNameInWorker, JobOccurrenceStatus.Queued);

        // The project of the occurrence decides, as for a workflow step, whose job object carries none.
        await GetDbContext().JobOccurrences.Where(o => o.Id == occurrence.Id).ExecuteUpdateAsync(s => s.SetProperty(o => o.ProjectId, projectId));

        job.ProjectId = 0;
        job.JobData = JsonSerializer.Serialize(new { prompt = "hi" });
        job.RoutingPattern = $"aibudget{Guid.NewGuid():N}.*";

        await using var rabbit = await RabbitQueue.BindAsync(_factory, job);

        var act = () => _serviceProvider.GetRequiredService<IRabbitMQPublisher>().PublishJobAsync(job, occurrence.Id);

        await act.Should().ThrowAsync<AiBudgetException>();
        (await rabbit.GetAsync()).Should().BeNull();
    }
}
