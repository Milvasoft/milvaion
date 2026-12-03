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
    public async Task ReportedTokens_ShouldNotLowerWhatIsSpent()
    {
        await InitializeAsync();

        var connection = await SeedConnectionAsync(limit: 1m);
        var answer = _factory.AiClient.Answer;

        try
        {
            // A server a member runs himself can report whatever it likes.
            foreach (var tokens in new[] { -1_000_000_000L, long.MinValue, long.MaxValue })
            {
                _factory.AiClient.Answer = (_, _) => new AiCompletion { Text = "x", Model = "m\0", StopReason = "end", InputTokens = tokens, OutputTokens = tokens };
                await Client.CompleteAsync(connection, new AiCompletionRequest { Prompt = "hi", MaxTokens = 10 }, new AiCallContext { Operation = "test" });
            }
        }
        finally
        {
            _factory.AiClient.Answer = answer;
        }

        var usages = await GetDbContext().AiUsages.AsNoTracking().Where(u => u.ProjectId == connection.ProjectId).ToListAsync();
        usages.Should().HaveCount(3, "every call is recorded").And.OnlyContain(u => u.Cost == null && u.InputTokens == null);
    }

    [Fact]
    public async Task CallsWithoutReportedTokens_ShouldCountAgainstAStopBudget()
    {
        await InitializeAsync();

        var connection = await SeedConnectionAsync(limit: 0.1m);
        var answer = _factory.AiClient.Answer;
        var calls = 0;

        try
        {
            _factory.AiClient.Answer = (_, _) => { calls++; return new AiCompletion { Text = new string('x', 3_000), StopReason = "end" }; };

            var act = async () =>
            {
                for (var i = 0; i < 300; i++)
                    await Client.CompleteAsync(connection, new AiCompletionRequest { Prompt = new string('y', 3_000), MaxTokens = 1_000 }, new AiCallContext { Operation = "test" });
            };

            await act.Should().ThrowAsync<AiBudgetException>();
        }
        finally
        {
            _factory.AiClient.Answer = answer;
        }

        calls.Should().BeLessThan(100);
        (await GetDbContext().AiUsages.AsNoTracking().Where(u => u.ProjectId == connection.ProjectId).ToListAsync()).Should().OnlyContain(u => u.Cost == null, "an unknown cost stays unknown");
    }

    [Fact]
    public async Task StoppedAnswers_ShouldCountAgainstAStopBudget()
    {
        await InitializeAsync();

        var connection = await SeedConnectionAsync(limit: 0.1m);
        var stopped = 0;

        var act = async () =>
        {
            for (var i = 0; i < 300; i++)
            {
                // Reads the first words and leaves, as Stop does: the provider charges, but no token count ever arrives.
                await foreach (var _ in Client.StreamAsync(connection, new AiCompletionRequest { Prompt = "hi", MaxTokens = 2_000 }, new AiCallContext { Operation = "test" }))
                    break;

                stopped++;
            }
        };

        await act.Should().ThrowAsync<AiBudgetException>();
        stopped.Should().BeLessThan(100);
    }

    private IAiConnectionClient Client => _serviceProvider.GetRequiredService<IAiConnectionClient>();

    /// <summary>A connection that costs 0.00001 a token, in a project with a stop budget.</summary>
    private async Task<AiConnection> SeedConnectionAsync(decimal limit)
    {
        var db = GetDbContext();
        var connection = new AiConnection { Id = Guid.CreateVersion7(), ProjectId = await SeedProjectAsync(), Name = "own", Provider = AiConnectionProvider.OpenAICompatible, BaseUrl = "http://llm.test/v1", DefaultModel = "m", InputPricePerMillion = 10, OutputPricePerMillion = 10 };

        db.AiConnections.Add(connection);
        db.AiBudgets.Add(new AiBudget { Id = Guid.CreateVersion7(), ProjectId = connection.ProjectId, Name = "cap", Limit = limit, Action = AiBudgetAction.Stop, Period = AiBudgetPeriod.Monthly });
        await db.SaveChangesAsync();

        return connection;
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
