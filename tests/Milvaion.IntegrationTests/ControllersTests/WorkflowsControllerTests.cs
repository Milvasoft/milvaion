using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Dtos.WorkflowDtos;
using Milvaion.Application.Features.Workflows.CancelWorkflow;
using Milvaion.Application.Features.Workflows.CreateWorkflow;
using Milvaion.Application.Features.Workflows.TriggerWorkflow;
using Milvaion.Application.Features.Workflows.UpdateWorkflow;
using Milvaion.IntegrationTests.BackgroundServices;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Milvasoft.Types.Structs;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.ControllersTests;

/// <summary>
/// Integration tests for WorkflowsController.
/// Tests workflow CRUD operations, triggering, and execution tracking.
/// According to copilot instructions, integration tests should obtain services like IMilvaLogger directly from the ServiceProvider instead of using stubs or mocks.
/// </summary>
[Collection(nameof(MilvaionTestCollection))]
public class WorkflowsControllerTests(CustomWebApplicationFactory factory, ITestOutputHelper output) : BackgroundServiceTestBase(factory, output)
{
    /// <summary>
    /// Marks a value as supplied on an update command. Fields left out are not touched by the handler.
    /// </summary>
    private static UpdateProperty<T> Updated<T>(T value) => new() { Value = value, IsUpdated = true };

    [Fact]
    public async Task GetWorkflows_ShouldReturnPaginatedList()
    {
        // Arrange
        await InitializeAsync();
        var client = await GetClient();

        // Create test workflow
        var workflow = await SeedWorkflowAsync("Test Workflow");

        // Act
        var request = new HttpRequestMessage(HttpMethod.Patch, "/api/v1/workflows")
        {
            Content = JsonContent.Create(new
            {
                pageNumber = 1,
                rowCount = 10
            })
        };
        var response = await client.SendAsync(request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var content = await response.Content.ReadAsStringAsync();
        content.Should().Contain(workflow.Id.ToString());
    }

    [Fact]
    public async Task GetWorkflowById_ShouldReturnWorkflowDetails()
    {
        // Arrange
        await InitializeAsync();
        var client = await GetClient();

        var workflow = await SeedWorkflowAsync("Test Workflow Detail");

        // Act
        var response = await client.GetAsync($"/api/v1/workflows/workflow?workflowId={workflow.Id}");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var content = await response.Content.ReadAsStringAsync();
        content.Should().Contain("Test Workflow Detail");
        content.Should().Contain(workflow.Id.ToString());
    }

    [Fact]
    public async Task CreateWorkflow_WithValidData_ShouldCreateSuccessfully()
    {
        // Arrange
        await InitializeAsync();
        var client = await GetClient();

        var job1 = await SeedScheduledJobAsync($"Job1_{Guid.CreateVersion7():N}");
        var job2 = await SeedScheduledJobAsync($"Job2_{Guid.CreateVersion7():N}");

        var command = new CreateWorkflowCommand
        {
            Name = "Integration Test Workflow",
            Description = "Workflow created in integration test",
            IsActive = true,
            FailureStrategy = WorkflowFailureStrategy.StopOnFirstFailure,
            MaxStepRetries = 3,
            TimeoutSeconds = 3600,
            Tags = "test,integration",
            Steps =
            [
                new CreateWorkflowStepDto
                {
                    TempId = "step1",
                    StepName = "First Step",
                    NodeType = WorkflowNodeType.Task,
                    JobId = job1.Id,
                    Order = 1
                },
                new CreateWorkflowStepDto
                {
                    TempId = "step2",
                    StepName = "Second Step",
                    NodeType = WorkflowNodeType.Task,
                    JobId = job2.Id,
                    Order = 2
                }
            ],
            Edges =
            [
                new CreateWorkflowEdgeDto
                {
                    TempId = "edge1",
                    SourceTempId = "step1",
                    TargetTempId = "step2",
                    Order = 1
                }
            ]
        };

        // Act
        var response = await client.PostAsJsonAsync("/api/v1/workflows/workflow", command);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<Response<Guid>>();
        result.Should().NotBeNull();
        result!.IsSuccess.Should().BeTrue();
        result.Data.Should().NotBeEmpty();

        // Verify workflow was created in database with correct definition
        var dbContext = GetDbContext();
        var createdWorkflow = await dbContext.Workflows.FindAsync(result.Data);
        createdWorkflow.Should().NotBeNull();
        createdWorkflow!.Name.Should().Be("Integration Test Workflow");
        createdWorkflow.Description.Should().Be("Workflow created in integration test");
        createdWorkflow.IsActive.Should().BeTrue();
        createdWorkflow.FailureStrategy.Should().Be(WorkflowFailureStrategy.StopOnFirstFailure);
        createdWorkflow.MaxStepRetries.Should().Be(3);
        createdWorkflow.TimeoutSeconds.Should().Be(3600);
        createdWorkflow.Tags.Should().Be("test,integration");

        // Verify step definitions
        createdWorkflow.Definition.Should().NotBeNull();
        createdWorkflow.Definition!.Steps.Should().HaveCount(2);

        var step1 = createdWorkflow.Definition.Steps.Single(s => s.StepName == "First Step");
        step1.NodeType.Should().Be(WorkflowNodeType.Task);
        step1.JobId.Should().Be(job1.Id);
        step1.Order.Should().Be(1);

        var step2 = createdWorkflow.Definition.Steps.Single(s => s.StepName == "Second Step");
        step2.NodeType.Should().Be(WorkflowNodeType.Task);
        step2.JobId.Should().Be(job2.Id);
        step2.Order.Should().Be(2);

        // Verify edges
        createdWorkflow.Definition.Edges.Should().HaveCount(1);
        var edge = createdWorkflow.Definition.Edges[0];
        edge.SourceStepId.Should().Be(step1.Id);
        edge.TargetStepId.Should().Be(step2.Id);
        edge.Order.Should().Be(1);
    }

    [Fact]
    public async Task CreateWorkflow_WithInvalidCronExpression_ShouldReturnBadRequest()
    {
        // Arrange
        await InitializeAsync();
        var client = await GetClient();

        var job = await SeedScheduledJobAsync($"Job_{Guid.CreateVersion7():N}");

        var command = new CreateWorkflowCommand
        {
            Name = "Invalid Cron Workflow",
            CronExpression = "invalid cron",
            Steps =
            [
                new CreateWorkflowStepDto
                {
                    TempId = "step1",
                    StepName = "Step 1",
                    NodeType = WorkflowNodeType.Task,
                    JobId = job.Id,
                    Order = 1
                }
            ]
        };

        // Act
        var response = await client.PostAsJsonAsync("/api/v1/workflows/workflow", command);

        // Assert
        var result = await response.Content.ReadFromJsonAsync<Response<Guid>>();
        result.Should().NotBeNull();
        result!.IsSuccess.Should().BeFalse();
        result.Messages.Should().Contain(m => m.Message.Contains("cron", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task UpdateWorkflow_WithValidData_ShouldUpdateSuccessfully()
    {
        // Arrange
        await InitializeAsync();
        var client = await GetClient();

        var workflow = await SeedWorkflowAsync("Original Workflow");
        var job = await SeedScheduledJobAsync($"UpdatedJob_{Guid.CreateVersion7():N}");

        var command = new UpdateWorkflowCommand
        {
            WorkflowId = workflow.Id,
            Name = Updated("Updated Workflow"),
            Description = Updated("Updated description"),
            IsActive = Updated(false),
            FailureStrategy = Updated(WorkflowFailureStrategy.ContinueOnFailure),
            MaxStepRetries = Updated(5),
            TimeoutSeconds = Updated<int?>(7200),
            Tags = Updated("updated,test"),
            Steps = Updated<List<CreateWorkflowStepDto>>(
            [
                new CreateWorkflowStepDto
                {
                    TempId = "step1",
                    StepName = "Updated Step",
                    NodeType = WorkflowNodeType.Task,
                    JobId = job.Id,
                    Order = 1
                }
            ]),
            Edges = Updated(new List<CreateWorkflowEdgeDto>())
        };

        // Act
        var response = await client.PutAsJsonAsync("/api/v1/workflows/workflow", command);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<Response<Guid>>();
        result.Should().NotBeNull();
        result!.IsSuccess.Should().BeTrue();

        // Verify workflow was updated with all properties
        var dbContext = GetDbContext();
        var updatedWorkflow = await dbContext.Workflows.FindAsync(workflow.Id);
        updatedWorkflow.Should().NotBeNull();
        updatedWorkflow!.Name.Should().Be("Updated Workflow");
        updatedWorkflow.Description.Should().Be("Updated description");
        updatedWorkflow.IsActive.Should().BeFalse();
        updatedWorkflow.FailureStrategy.Should().Be(WorkflowFailureStrategy.ContinueOnFailure);
        updatedWorkflow.MaxStepRetries.Should().Be(5);
        updatedWorkflow.TimeoutSeconds.Should().Be(7200);
        updatedWorkflow.Tags.Should().Be("updated,test");

        // Verify step definition was replaced
        updatedWorkflow.Definition.Should().NotBeNull();
        updatedWorkflow.Definition!.Steps.Should().HaveCount(1);
        var step = updatedWorkflow.Definition.Steps[0];
        step.StepName.Should().Be("Updated Step");
        step.NodeType.Should().Be(WorkflowNodeType.Task);
        step.JobId.Should().Be(job.Id);
        step.Order.Should().Be(1);

        // Verify edges are empty
        updatedWorkflow.Definition.Edges.Should().BeEmpty();

        // Verify version was incremented (definition changed)
        updatedWorkflow.Version.Should().BeGreaterThan(1);
    }

    [Fact]
    public async Task DeleteWorkflow_ShouldDeleteSuccessfully()
    {
        // Arrange
        await InitializeAsync();
        var client = await GetClient();

        var workflow = await SeedWorkflowAsync("Workflow To Delete");

        // Act
        var response = await client.DeleteAsync($"/api/v1/workflows/workflow?workflowId={workflow.Id}");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        // Verify workflow is deleted
        var dbContext = GetDbContext();
        var deletedWorkflow = await dbContext.Workflows.FindAsync(workflow.Id);
        deletedWorkflow.Should().BeNull();
    }

    [Fact]
    public async Task TriggerWorkflow_ShouldCreateWorkflowRun()
    {
        // Arrange
        await InitializeAsync();
        var client = await GetClient();

        var workflow = await SeedWorkflowAsync("Workflow To Trigger", isActive: true);

        var command = new TriggerWorkflowCommand
        {
            WorkflowId = workflow.Id,
            Reason = "Integration test trigger"
        };

        // Act
        var response = await client.PostAsJsonAsync("/api/v1/workflows/workflow/trigger", command);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<Response<TriggerWorkflowResponse>>();
        result.Should().NotBeNull();
        result!.IsSuccess.Should().BeTrue();

        // Verify run was created
        var dbContext = GetDbContext();
        var createdRun = await dbContext.WorkflowRuns.FirstOrDefaultAsync(r => r.WorkflowId == workflow.Id);
        createdRun.Should().NotBeNull();
        createdRun!.TriggerReason.Should().Be("Integration test trigger");
    }

    [Fact]
    public async Task TriggerWorkflow_InactiveWorkflow_ShouldReturnBadRequest()
    {
        // Arrange
        await InitializeAsync();
        var client = await GetClient();

        var workflow = await SeedWorkflowAsync("Inactive Workflow", isActive: false);

        var command = new TriggerWorkflowCommand
        {
            WorkflowId = workflow.Id,
            Reason = "Should fail"
        };

        // Act
        var response = await client.PostAsJsonAsync("/api/v1/workflows/workflow/trigger", command);

        // Assert
        var result = await response.Content.ReadFromJsonAsync<Response<TriggerWorkflowResponse>>();
        result.Should().NotBeNull();
        result!.IsSuccess.Should().BeFalse();
        result.Messages.Should().Contain(m => m.Message.Contains("not active", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GetWorkflowRuns_ShouldReturnPaginatedRuns()
    {
        // Arrange
        await InitializeAsync();
        var client = await GetClient();

        var workflow = await SeedWorkflowAsync("Workflow With Runs");
        var run = await SeedWorkflowRunAsync(workflow.Id, WorkflowStatus.Running);

        // Act
        var request = new HttpRequestMessage(HttpMethod.Patch, "/api/v1/workflows/runs")
        {
            Content = JsonContent.Create(new
            {
                pageNumber = 1,
                rowCount = 10
            })
        };
        var response = await client.SendAsync(request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var content = await response.Content.ReadAsStringAsync();
        content.Should().Contain(run.Id.ToString());
    }

    [Fact]
    public async Task GetWorkflowRunDetail_ShouldReturnRunWithSteps()
    {
        // Arrange
        await InitializeAsync();
        var client = await GetClient();

        var workflow = await SeedWorkflowAsync("Workflow For Run Detail");
        var run = await SeedWorkflowRunAsync(workflow.Id, WorkflowStatus.Completed);

        // Act
        var response = await client.GetAsync($"/api/v1/workflows/runs/run?runId={run.Id}");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var content = await response.Content.ReadAsStringAsync();
        content.Should().Contain(run.Id.ToString());
    }

    [Fact]
    public async Task CancelWorkflow_ShouldCancelRunningRun()
    {
        // Arrange
        await InitializeAsync();
        var client = await GetClient();

        var workflow = await SeedWorkflowAsync("Workflow To Cancel");
        var run = await SeedWorkflowRunAsync(workflow.Id, WorkflowStatus.Running);

        // Act
        var response = await client.PostAsJsonAsync("/api/v1/workflows/workflow/cancel", new CancelWorkflowCommand { WorkflowRunId = run.Id });

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        // Verify run is cancelled
        var dbContext = GetDbContext();
        var cancelledRun = await dbContext.WorkflowRuns.FindAsync(run.Id);
        cancelledRun.Should().NotBeNull();
        cancelledRun!.Status.Should().Be(WorkflowStatus.Cancelled);
    }

    [Fact]
    public async Task CreateWorkflow_WithConditionalBranching_ShouldCreateSuccessfully()
    {
        // Arrange
        await InitializeAsync();
        var client = await GetClient();

        var sourceJob = await SeedScheduledJobAsync($"SourceJob_{Guid.CreateVersion7():N}");
        var job1 = await SeedScheduledJobAsync($"TruePathJob_{Guid.CreateVersion7():N}");
        var job2 = await SeedScheduledJobAsync($"FalsePathJob_{Guid.CreateVersion7():N}");

        var command = new CreateWorkflowCommand
        {
            Name = "Conditional Workflow",
            Description = "Workflow with conditional branching",
            Steps =
            [
                new CreateWorkflowStepDto
                {
                    TempId = "source",
                    Key = "source",
                    StepName = "Source",
                    NodeType = WorkflowNodeType.Task,
                    JobId = sourceJob.Id,
                    Order = 0
                },
                new CreateWorkflowStepDto
                {
                    TempId = "condition",
                    StepName = "Check Condition",
                    NodeType = WorkflowNodeType.Condition,
                    Config = new JsonObject { ["expression"] = "{{ steps.source.result.status == 'success' }}" },
                    Order = 1
                },
                new CreateWorkflowStepDto
                {
                    TempId = "trueTask",
                    StepName = "True Path",
                    NodeType = WorkflowNodeType.Task,
                    JobId = job1.Id,
                    Order = 2
                },
                new CreateWorkflowStepDto
                {
                    TempId = "falseTask",
                    StepName = "False Path",
                    NodeType = WorkflowNodeType.Task,
                    JobId = job2.Id,
                    Order = 3
                }
            ],
            Edges =
            [
                new CreateWorkflowEdgeDto
                {
                    TempId = "edgeSource",
                    SourceTempId = "source",
                    TargetTempId = "condition",
                    Order = 0
                },
                new CreateWorkflowEdgeDto
                {
                    TempId = "edgeTrue",
                    SourceTempId = "condition",
                    TargetTempId = "trueTask",
                    SourcePort = "true",
                    Order = 1
                },
                new CreateWorkflowEdgeDto
                {
                    TempId = "edgeFalse",
                    SourceTempId = "condition",
                    TargetTempId = "falseTask",
                    SourcePort = "false",
                    Order = 2
                }
            ]
        };

        // Act
        var response = await client.PostAsJsonAsync("/api/v1/workflows/workflow", command);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<Response<Guid>>();
        result.Should().NotBeNull();
        result!.IsSuccess.Should().BeTrue();

        // Verify workflow was created with correct node types and edges
        var dbContext = GetDbContext();
        var createdWorkflow = await dbContext.Workflows.FindAsync(result.Data);
        createdWorkflow.Should().NotBeNull();
        createdWorkflow!.Name.Should().Be("Conditional Workflow");

        createdWorkflow.Definition.Should().NotBeNull();
        createdWorkflow.Definition!.Steps.Should().HaveCount(4);

        // Verify condition node
        var conditionStep = createdWorkflow.Definition.Steps.Single(s => s.StepName == "Check Condition");
        conditionStep.NodeType.Should().Be(WorkflowNodeType.Condition);
        conditionStep.JobId.Should().BeNull();
        conditionStep.Config["expression"].GetValue<string>().Should().Be("{{ steps.source.result.status == 'success' }}");
        conditionStep.Order.Should().Be(1);

        // Verify task nodes
        var trueStep = createdWorkflow.Definition.Steps.Single(s => s.StepName == "True Path");
        trueStep.NodeType.Should().Be(WorkflowNodeType.Task);
        trueStep.JobId.Should().Be(job1.Id);

        var falseStep = createdWorkflow.Definition.Steps.Single(s => s.StepName == "False Path");
        falseStep.NodeType.Should().Be(WorkflowNodeType.Task);
        falseStep.JobId.Should().Be(job2.Id);

        // Verify edges with source ports
        createdWorkflow.Definition.Edges.Should().HaveCount(3);

        var trueEdge = createdWorkflow.Definition.Edges.Single(e => e.SourcePort == "true");
        trueEdge.SourceStepId.Should().Be(conditionStep.Id);
        trueEdge.TargetStepId.Should().Be(trueStep.Id);
        trueEdge.Order.Should().Be(1);

        var falseEdge = createdWorkflow.Definition.Edges.Single(e => e.SourcePort == "false");
        falseEdge.SourceStepId.Should().Be(conditionStep.Id);
        falseEdge.TargetStepId.Should().Be(falseStep.Id);
        falseEdge.Order.Should().Be(2);
    }

    [Fact]
    public async Task CreateWorkflow_WithInput_ShouldCreateSuccessfully()
    {
        // Arrange
        await InitializeAsync();
        var client = await GetClient();

        var job1 = await SeedScheduledJobAsync($"ExtractJob_{Guid.CreateVersion7():N}");
        var job2 = await SeedScheduledJobAsync($"TransformJob_{Guid.CreateVersion7():N}");

        var command = new CreateWorkflowCommand
        {
            Name = "Data Mapping Workflow",
            Description = "Workflow with data mappings between steps",
            Steps =
            [
                new CreateWorkflowStepDto
                {
                    TempId = "extract",
                    Key = "extract",
                    StepName = "Extract Data",
                    NodeType = WorkflowNodeType.Task,
                    JobId = job1.Id,
                    Order = 1
                },
                new CreateWorkflowStepDto
                {
                    TempId = "transform",
                    StepName = "Transform Data",
                    NodeType = WorkflowNodeType.Task,
                    JobId = job2.Id,
                    Order = 2,
                    Input = new JsonObject { ["inputUserId"] = "{{ steps.extract.result.userId }}", ["inputData"] = "{{ steps.extract.result.data }}" }
                }
            ],
            Edges =
            [
                new CreateWorkflowEdgeDto
                {
                    TempId = "edge1",
                    SourceTempId = "extract",
                    TargetTempId = "transform",
                    Order = 1
                }
            ]
        };

        // Act
        var response = await client.PostAsJsonAsync("/api/v1/workflows/workflow", command);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<Response<Guid>>();
        result.Should().NotBeNull();
        result!.IsSuccess.Should().BeTrue();

        // Verify workflow was created with data mappings
        var dbContext = GetDbContext();
        var createdWorkflow = await dbContext.Workflows.FindAsync(result.Data);
        createdWorkflow.Should().NotBeNull();
        createdWorkflow!.Name.Should().Be("Data Mapping Workflow");

        createdWorkflow.Definition.Should().NotBeNull();
        createdWorkflow.Definition!.Steps.Should().HaveCount(2);

        // Verify extract step has no mappings
        var extractStep = createdWorkflow.Definition.Steps.Single(s => s.StepName == "Extract Data");
        extractStep.NodeType.Should().Be(WorkflowNodeType.Task);
        extractStep.Input.Should().BeNull();

        // Verify transform step has data mappings
        var transformStep = createdWorkflow.Definition.Steps.Single(s => s.StepName == "Transform Data");
        transformStep.NodeType.Should().Be(WorkflowNodeType.Task);
        transformStep.Input["inputUserId"].GetValue<string>().Should().Be("{{ steps.extract.result.userId }}");
        transformStep.Input["inputData"].GetValue<string>().Should().Be("{{ steps.extract.result.data }}");
        transformStep.Key.Should().Be("transform_data", "a step without a key gets one from its name");

        // Verify edge
        createdWorkflow.Definition.Edges.Should().HaveCount(1);
        var edge = createdWorkflow.Definition.Edges[0];
        edge.SourceStepId.Should().Be(extractStep.Id);
        edge.TargetStepId.Should().Be(transformStep.Id);
    }

    [Theory]
    [InlineData("result.status == 'success'", null, "Step 'Gate', Config.expression")]
    [InlineData("{{ true }}", "{{ steps.unknown.result }}", "Step 'Next', Input.x")]
    public async Task CreateWorkflow_WithBadConditionOrInput_ShouldBeRejected(string expression, string input, string expectedMessage)
    {
        await InitializeAsync();
        var client = await GetClient();

        var job = await SeedScheduledJobAsync($"BadDefinitionJob_{Guid.CreateVersion7():N}");

        var command = new CreateWorkflowCommand
        {
            Name = "Bad Definition Workflow",
            Steps =
            [
                new CreateWorkflowStepDto { TempId = "source", StepName = "Source", NodeType = WorkflowNodeType.Task, JobId = job.Id, Order = 1 },
                new CreateWorkflowStepDto { TempId = "gate", StepName = "Gate", NodeType = WorkflowNodeType.Condition, Config = new JsonObject { ["expression"] = expression }, Order = 2 },
                new CreateWorkflowStepDto { TempId = "next", StepName = "Next", NodeType = WorkflowNodeType.Task, JobId = job.Id, Input = new JsonObject { ["x"] = input }, Order = 3 },
            ],
            Edges =
            [
                new CreateWorkflowEdgeDto { TempId = "e1", SourceTempId = "source", TargetTempId = "gate", Order = 1 },
                new CreateWorkflowEdgeDto { TempId = "e2", SourceTempId = "gate", TargetTempId = "next", SourcePort = "true", Order = 2 },
            ]
        };

        var response = await client.PostAsJsonAsync("/api/v1/workflows/workflow", command);

        var result = await response.Content.ReadFromJsonAsync<Response<Guid>>();
        result!.IsSuccess.Should().BeFalse();
        result.Messages.Should().Contain(m => m.Message.StartsWith(expectedMessage));
    }

    [Fact]
    public async Task TriggerWorkflow_WithInput_ShouldCheckAndStoreIt()
    {
        await InitializeAsync();
        var client = await GetClient();
        var job = await SeedScheduledJobAsync($"InputJob_{Guid.CreateVersion7():N}");

        var created = await (await client.PostAsJsonAsync("/api/v1/workflows/workflow", new CreateWorkflowCommand
        {
            Name = "Input Workflow",
            InputSchema = JsonNode.Parse("""{"type":"object","required":["id"],"properties":{"id":{"type":"integer"}}}""").AsObject(),
            Steps = [new CreateWorkflowStepDto { TempId = "a", Key = "a", StepName = "A", NodeType = WorkflowNodeType.Task, JobId = job.Id, Input = new JsonObject { ["x"] = "{{ input.id }}" } }],
        })).Content.ReadFromJsonAsync<Response<Guid>>();

        created!.IsSuccess.Should().BeTrue();

        foreach (var bad in new JsonNode[] { null, new JsonObject(), new JsonObject { ["id"] = "private" } })
        {
            var rejected = await (await client.PostAsJsonAsync("/api/v1/workflows/workflow/trigger", new { workflowId = created.Data, input = bad })).Content.ReadFromJsonAsync<Response<TriggerWorkflowResponse>>();

            rejected!.IsSuccess.Should().BeFalse();
            rejected.Messages.Should().ContainSingle().Which.Message.Should().Contain("input.id").And.NotContain("private");
        }

        var triggered = await (await client.PostAsJsonAsync("/api/v1/workflows/workflow/trigger", new { workflowId = created.Data, input = new { id = 7 } })).Content.ReadFromJsonAsync<Response<TriggerWorkflowResponse>>();

        triggered!.IsSuccess.Should().BeTrue();

        var run = JsonDocument.Parse(await client.GetStringAsync($"/api/v1/workflows/runs/run?RunId={triggered.Data.Id}")).RootElement.GetProperty("data");
        run.GetProperty("input").GetProperty("id").GetInt32().Should().Be(7);
    }

    [Fact]
    public async Task PreviewExpression_ShouldReturnValueTypeOrError()
    {
        await InitializeAsync();
        var client = await GetClient();

        async Task<JsonElement> PreviewAsync(string template)
        {
            var response = await client.PostAsJsonAsync("/api/v1/workflows/expressions/preview", new { template, context = new { input = new { items = new[] { 1, 2 } } } });

            response.StatusCode.Should().Be(HttpStatusCode.OK);

            return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("data");
        }

        var preview = await PreviewAsync("{{ input.items }}");
        preview.GetProperty("value").GetRawText().Should().Be("[1,2]");
        preview.GetProperty("type").GetString().Should().Be("array");

        (await PreviewAsync("{{ nope }}")).GetProperty("error").GetString().Should().Contain("nope");
    }

    [Fact]
    public async Task CreateWorkflow_WithAllStepProperties_ShouldPersistAllFields()
    {
        // Arrange
        await InitializeAsync();
        var client = await GetClient();

        var job = await SeedScheduledJobAsync($"FullPropsJob_{Guid.CreateVersion7():N}");

        var command = new CreateWorkflowCommand
        {
            Name = "Full Properties Workflow",
            Steps =
            [
                new CreateWorkflowStepDto
                {
                    TempId = "step1",
                    StepName = "Full Step",
                    NodeType = WorkflowNodeType.Task,
                    JobId = job.Id,
                    Order = 1,
                    DelaySeconds = 30,
                    Key = "full_step",
                    Input = new JsonObject { ["key"] = "value" },
                    PositionX = 100.5,
                    PositionY = 200.75,
                    Config = new JsonObject { ["timeout"] = 60 }
                }
            ],
            Edges = []
        };

        // Act
        var response = await client.PostAsJsonAsync("/api/v1/workflows/workflow", command);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<Response<Guid>>();
        result!.IsSuccess.Should().BeTrue();

        var dbContext = GetDbContext();
        var workflow = await dbContext.Workflows.FindAsync(result.Data);
        workflow.Should().NotBeNull();

        var step = workflow!.Definition!.Steps.Single();
        step.NodeType.Should().Be(WorkflowNodeType.Task);
        step.JobId.Should().Be(job.Id);
        step.StepName.Should().Be("Full Step");
        step.Order.Should().Be(1);
        step.DelaySeconds.Should().Be(30);
        step.Key.Should().Be("full_step");
        step.Input["key"].GetValue<string>().Should().Be("value");
        step.PositionX.Should().Be(100.5);
        step.PositionY.Should().Be(200.75);
        step.Config["timeout"].GetValue<int>().Should().Be(60);
    }

    [Fact]
    public async Task CreateWorkflow_WithMergeNode_ShouldPersistNodeType()
    {
        // Arrange
        await InitializeAsync();
        var client = await GetClient();

        var job1 = await SeedScheduledJobAsync($"BranchA_{Guid.CreateVersion7():N}");
        var job2 = await SeedScheduledJobAsync($"BranchB_{Guid.CreateVersion7():N}");
        var job3 = await SeedScheduledJobAsync($"AfterMerge_{Guid.CreateVersion7():N}");

        var command = new CreateWorkflowCommand
        {
            Name = "Merge Node Workflow",
            Steps =
            [
                new CreateWorkflowStepDto { TempId = "a", StepName = "Branch A", NodeType = WorkflowNodeType.Task, JobId = job1.Id, Order = 1 },
                new CreateWorkflowStepDto { TempId = "b", StepName = "Branch B", NodeType = WorkflowNodeType.Task, JobId = job2.Id, Order = 2 },
                new CreateWorkflowStepDto { TempId = "merge", StepName = "Merge Point", NodeType = WorkflowNodeType.Merge, Order = 3 },
                new CreateWorkflowStepDto { TempId = "after", StepName = "After Merge", NodeType = WorkflowNodeType.Task, JobId = job3.Id, Order = 4 },
            ],
            Edges =
            [
                new CreateWorkflowEdgeDto { TempId = "e1", SourceTempId = "a", TargetTempId = "merge", Order = 1 },
                new CreateWorkflowEdgeDto { TempId = "e2", SourceTempId = "b", TargetTempId = "merge", Order = 2 },
                new CreateWorkflowEdgeDto { TempId = "e3", SourceTempId = "merge", TargetTempId = "after", Order = 3 },
            ]
        };

        // Act
        var response = await client.PostAsJsonAsync("/api/v1/workflows/workflow", command);

        // Assert
        var result = await response.Content.ReadFromJsonAsync<Response<Guid>>();
        result!.IsSuccess.Should().BeTrue();

        var dbContext = GetDbContext();
        var workflow = await dbContext.Workflows.FindAsync(result.Data);
        workflow!.Definition!.Steps.Should().HaveCount(4);

        var mergeStep = workflow.Definition.Steps.Single(s => s.StepName == "Merge Point");
        mergeStep.NodeType.Should().Be(WorkflowNodeType.Merge);
        mergeStep.JobId.Should().BeNull();

        // Verify edges converge into the merge node
        workflow.Definition.Edges.Should().HaveCount(3);
        var mergeIncomingEdges = workflow.Definition.Edges.Where(e => e.TargetStepId == mergeStep.Id).ToList();
        mergeIncomingEdges.Should().HaveCount(2);
    }

    [Fact]
    public async Task CreateWorkflow_WithEdgeLabelsAndConfig_ShouldPersistEdgeFields()
    {
        // Arrange
        await InitializeAsync();
        var client = await GetClient();

        var job1 = await SeedScheduledJobAsync($"EdgeJob1_{Guid.CreateVersion7():N}");
        var job2 = await SeedScheduledJobAsync($"EdgeJob2_{Guid.CreateVersion7():N}");

        var command = new CreateWorkflowCommand
        {
            Name = "Edge Properties Workflow",
            Steps =
            [
                new CreateWorkflowStepDto { TempId = "s1", StepName = "Step 1", NodeType = WorkflowNodeType.Task, JobId = job1.Id, Order = 1 },
                new CreateWorkflowStepDto { TempId = "s2", StepName = "Step 2", NodeType = WorkflowNodeType.Task, JobId = job2.Id, Order = 2 },
            ],
            Edges =
            [
                new CreateWorkflowEdgeDto
                {
                    TempId = "e1",
                    SourceTempId = "s1",
                    TargetTempId = "s2",
                    SourcePort = "success",
                    TargetPort = "input",
                    Label = "data-flow",
                    Order = 1,
                    EdgeConfigJson = @"{""weight"": 1}"
                }
            ]
        };

        // Act
        var response = await client.PostAsJsonAsync("/api/v1/workflows/workflow", command);

        // Assert
        var result = await response.Content.ReadFromJsonAsync<Response<Guid>>();
        result!.IsSuccess.Should().BeTrue();

        var dbContext = GetDbContext();
        var workflow = await dbContext.Workflows.FindAsync(result.Data);
        var edge = workflow!.Definition!.Edges.Single();
        edge.SourcePort.Should().Be("success");
        edge.TargetPort.Should().Be("input");
        edge.Label.Should().Be("data-flow");
        edge.EdgeConfigJson.Should().Contain("weight");
        edge.Order.Should().Be(1);
    }

    [Fact]
    public async Task UpdateWorkflow_WithEdges_ShouldPersistEdgesAndCreateVersion()
    {
        // Arrange
        await InitializeAsync();
        var client = await GetClient();

        var workflow = await SeedWorkflowAsync("Workflow Before Edge Update");
        var job1 = await SeedScheduledJobAsync($"EdgeUpdateJob1_{Guid.CreateVersion7():N}");
        var job2 = await SeedScheduledJobAsync($"EdgeUpdateJob2_{Guid.CreateVersion7():N}");

        var command = new UpdateWorkflowCommand
        {
            WorkflowId = workflow.Id,
            Name = Updated("Workflow After Edge Update"),
            Description = Updated(workflow.Description),
            IsActive = Updated(true),
            FailureStrategy = Updated(WorkflowFailureStrategy.StopOnFirstFailure),
            MaxStepRetries = Updated(3),
            TimeoutSeconds = Updated<int?>(3600),
            Tags = Updated("test"),
            Steps = Updated<List<CreateWorkflowStepDto>>(
            [
                new CreateWorkflowStepDto { TempId = "s1", StepName = "Step A", NodeType = WorkflowNodeType.Task, JobId = job1.Id, Order = 1 },
                new CreateWorkflowStepDto { TempId = "s2", StepName = "Step B", NodeType = WorkflowNodeType.Task, JobId = job2.Id, Order = 2 },
            ]),
            Edges = Updated<List<CreateWorkflowEdgeDto>>(
            [
                new CreateWorkflowEdgeDto
                {
                    TempId = "e1",
                    SourceTempId = "s1",
                    TargetTempId = "s2",
                    Label = "updated-edge",
                    Order = 1
                }
            ])
        };

        // Act
        var response = await client.PutAsJsonAsync("/api/v1/workflows/workflow", command);

        // Assert
        var result = await response.Content.ReadFromJsonAsync<Response<Guid>>();
        result!.IsSuccess.Should().BeTrue();

        var dbContext = GetDbContext();
        var updated = await dbContext.Workflows.FindAsync(workflow.Id);
        updated.Should().NotBeNull();
        updated!.Name.Should().Be("Workflow After Edge Update");

        // Verify steps
        updated.Definition!.Steps.Should().HaveCount(2);
        updated.Definition.Steps.Should().Contain(s => s.StepName == "Step A" && s.NodeType == WorkflowNodeType.Task);
        updated.Definition.Steps.Should().Contain(s => s.StepName == "Step B" && s.NodeType == WorkflowNodeType.Task);

        // Verify edges persisted
        updated.Definition.Edges.Should().HaveCount(1);
        var edge = updated.Definition.Edges.Single();
        edge.Label.Should().Be("updated-edge");

        var stepA = updated.Definition.Steps.Single(s => s.StepName == "Step A");
        var stepB = updated.Definition.Steps.Single(s => s.StepName == "Step B");
        edge.SourceStepId.Should().Be(stepA.Id);
        edge.TargetStepId.Should().Be(stepB.Id);

        // Verify version snapshot was created
        updated.Version.Should().BeGreaterThan(1);
        updated.Versions.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task CreateWorkflow_WithCircularDependency_ShouldFail()
    {
        // Arrange
        await InitializeAsync();
        var client = await GetClient();

        var job1 = await SeedScheduledJobAsync($"CycleJob1_{Guid.CreateVersion7():N}");
        var job2 = await SeedScheduledJobAsync($"CycleJob2_{Guid.CreateVersion7():N}");

        var command = new CreateWorkflowCommand
        {
            Name = "Circular Workflow",
            Steps =
            [
                new CreateWorkflowStepDto { TempId = "s1", StepName = "Step 1", NodeType = WorkflowNodeType.Task, JobId = job1.Id, Order = 1 },
                new CreateWorkflowStepDto { TempId = "s2", StepName = "Step 2", NodeType = WorkflowNodeType.Task, JobId = job2.Id, Order = 2 },
            ],
            Edges =
            [
                new CreateWorkflowEdgeDto { TempId = "e1", SourceTempId = "s1", TargetTempId = "s2", Order = 1 },
                new CreateWorkflowEdgeDto { TempId = "e2", SourceTempId = "s2", TargetTempId = "s1", Order = 2 },
            ]
        };

        // Act
        var response = await client.PostAsJsonAsync("/api/v1/workflows/workflow", command);

        // Assert
        var result = await response.Content.ReadFromJsonAsync<Response<Guid>>();
        result.Should().NotBeNull();
        result!.IsSuccess.Should().BeFalse();
        result.Messages.Should().Contain(m => m.Message.Contains("circular", StringComparison.OrdinalIgnoreCase)
                                             || m.Message.Contains("DAG", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CreateWorkflow_WithNonExistentJob_ShouldFail()
    {
        // Arrange
        await InitializeAsync();
        var client = await GetClient();

        var command = new CreateWorkflowCommand
        {
            Name = "Bad Job Workflow",
            Steps =
            [
                new CreateWorkflowStepDto
                {
                    TempId = "s1",
                    StepName = "Step 1",
                    NodeType = WorkflowNodeType.Task,
                    JobId = Guid.CreateVersion7(),
                    Order = 1
                }
            ],
            Edges = []
        };

        // Act
        var response = await client.PostAsJsonAsync("/api/v1/workflows/workflow", command);

        // Assert
        var result = await response.Content.ReadFromJsonAsync<Response<Guid>>();
        result.Should().NotBeNull();
        result!.IsSuccess.Should().BeFalse();
        result.Messages.Should().Contain(m => m.Message.Contains("not found", StringComparison.OrdinalIgnoreCase)
                                             || m.Message.Contains("Jobs", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task UpdateWorkflow_WithNodeTypeChange_ShouldPersistNewNodeType()
    {
        // Arrange
        await InitializeAsync();
        var client = await GetClient();

        var workflow = await SeedWorkflowAsync("NodeType Change Workflow");
        var job = await SeedScheduledJobAsync($"NTJob_{Guid.CreateVersion7():N}");

        // Update: replace the single Task step with a Task + Condition + Task
        var command = new UpdateWorkflowCommand
        {
            WorkflowId = workflow.Id,
            Name = Updated(workflow.Name),
            Description = Updated(workflow.Description),
            IsActive = Updated(true),
            FailureStrategy = Updated(WorkflowFailureStrategy.StopOnFirstFailure),
            MaxStepRetries = Updated(3),
            TimeoutSeconds = Updated<int?>(3600),
            Tags = Updated("test"),
            Steps = Updated<List<CreateWorkflowStepDto>>(
            [
                new CreateWorkflowStepDto
                {
                    TempId = "source",
                    Key = "source",
                    StepName = "Source Step",
                    NodeType = WorkflowNodeType.Task,
                    JobId = job.Id,
                    Order = 0
                },
                new CreateWorkflowStepDto
                {
                    TempId = "cond",
                    StepName = "Condition Step",
                    NodeType = WorkflowNodeType.Condition,
                    Config = new JsonObject { ["expression"] = "{{ steps.source.result.count > 0 }}" },
                    Order = 1
                },
                new CreateWorkflowStepDto
                {
                    TempId = "task",
                    StepName = "Task Step",
                    NodeType = WorkflowNodeType.Task,
                    JobId = job.Id,
                    Order = 2
                }
            ]),
            Edges = Updated<List<CreateWorkflowEdgeDto>>(
            [
                new CreateWorkflowEdgeDto { TempId = "e0", SourceTempId = "source", TargetTempId = "cond", Order = 0 },
                new CreateWorkflowEdgeDto { TempId = "e1", SourceTempId = "cond", TargetTempId = "task", SourcePort = "true", Order = 1 }
            ])
        };

        // Act
        var response = await client.PutAsJsonAsync("/api/v1/workflows/workflow", command);

        // Assert
        var result = await response.Content.ReadFromJsonAsync<Response<Guid>>();
        result!.IsSuccess.Should().BeTrue();

        var dbContext = GetDbContext();
        var updated = await dbContext.Workflows.FindAsync(workflow.Id);

        updated!.Definition!.Steps.Should().HaveCount(3);

        var condStep = updated.Definition.Steps.Single(s => s.StepName == "Condition Step");
        condStep.NodeType.Should().Be(WorkflowNodeType.Condition);
        condStep.JobId.Should().BeNull();
        condStep.Config["expression"].GetValue<string>().Should().Contain("result.count > 0");

        var taskStep = updated.Definition.Steps.Single(s => s.StepName == "Task Step");
        taskStep.NodeType.Should().Be(WorkflowNodeType.Task);
        taskStep.JobId.Should().Be(job.Id);

        // Verify edge with source port
        updated.Definition.Edges.Should().HaveCount(2);
        updated.Definition.Edges.Should().ContainSingle(e => e.SourcePort == "true" && e.TargetStepId == taskStep.Id);
    }

    /// <summary>
    /// A field that is not sent must survive the update untouched. This is the whole point of wrapping the
    /// command: the previous full-replace shape blanked anything the caller forgot to include.
    /// </summary>
    [Fact]
    public async Task UpdateWorkflow_WithOnlyName_ShouldLeaveEverythingElseIntact()
    {
        // Arrange
        await InitializeAsync();
        var client = await GetClient();

        var workflow = await SeedWorkflowAsync("Before Rename");
        var originalStepCount = workflow.Definition.Steps.Count;

        var command = new UpdateWorkflowCommand
        {
            WorkflowId = workflow.Id,
            Name = Updated("After Rename")
        };

        // Act
        var response = await client.PutAsJsonAsync("/api/v1/workflows/workflow", command);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<Response<Guid>>();
        result!.IsSuccess.Should().BeTrue();

        var dbContext = GetDbContext();
        var updated = await dbContext.Workflows.FindAsync(workflow.Id);

        updated!.Name.Should().Be("After Rename");
        updated.Description.Should().Be(workflow.Description);
        updated.Tags.Should().Be(workflow.Tags);
        updated.MaxStepRetries.Should().Be(workflow.MaxStepRetries);
        updated.TimeoutSeconds.Should().Be(workflow.TimeoutSeconds);
        updated.FailureStrategy.Should().Be(workflow.FailureStrategy);
        updated.Definition.Steps.Should().HaveCount(originalStepCount);
    }

    /// <summary>
    /// Steps and edges are replaced as one unit. Accepting steps alone would silently drop every edge.
    /// </summary>
    [Fact]
    public async Task UpdateWorkflow_WithStepsButNoEdges_ShouldFail()
    {
        // Arrange
        await InitializeAsync();
        var client = await GetClient();

        var workflow = await SeedWorkflowAsync("Unit Guard Workflow");
        var job = await SeedScheduledJobAsync($"UnitGuardJob_{Guid.CreateVersion7():N}");

        var command = new UpdateWorkflowCommand
        {
            WorkflowId = workflow.Id,
            Steps = Updated<List<CreateWorkflowStepDto>>(
            [
                new CreateWorkflowStepDto { TempId = "s1", StepName = "Lonely Step", NodeType = WorkflowNodeType.Task, JobId = job.Id, Order = 1 }
            ])
            // Edges deliberately left untouched.
        };

        // Act
        var response = await client.PutAsJsonAsync("/api/v1/workflows/workflow", command);

        // Assert
        var result = await response.Content.ReadFromJsonAsync<Response<Guid>>();
        result!.IsSuccess.Should().BeFalse();
    }

    /// <summary>
    /// Pausing a workflow while it is running used to be impossible: steps were mandatory on every update, so the
    /// active-run guard rejected even a metadata-only change. Metadata updates now skip that guard.
    /// </summary>
    [Fact]
    public async Task UpdateWorkflow_PausingWhileRunActive_ShouldSucceed()
    {
        // Arrange
        await InitializeAsync();
        var client = await GetClient();

        var workflow = await SeedWorkflowAsync("Running Workflow");

        var dbContext = GetDbContext();

        dbContext.Set<WorkflowRun>().Add(new WorkflowRun
        {
            Id = Guid.CreateVersion7(),
            WorkflowId = workflow.Id,
            Status = WorkflowStatus.Running,
            StartTime = DateTime.UtcNow
        });

        await dbContext.SaveChangesAsync();

        var command = new UpdateWorkflowCommand
        {
            WorkflowId = workflow.Id,
            IsActive = Updated(false)
        };

        // Act
        var response = await client.PutAsJsonAsync("/api/v1/workflows/workflow", command);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<Response<Guid>>();
        result!.IsSuccess.Should().BeTrue();

        var verifyContext = GetDbContext();
        var updated = await verifyContext.Workflows.FindAsync(workflow.Id);
        updated!.IsActive.Should().BeFalse();
    }

    /// <summary>
    /// The definition can be changed while a run is active, too: the run keeps its version.
    /// </summary>
    [Fact]
    public async Task UpdateWorkflow_ChangingDefinitionWhileRunActive_ShouldKeepTheVersionOfTheRun()
    {
        // Arrange
        await InitializeAsync();
        var client = await GetClient();

        var workflow = await SeedWorkflowAsync("Busy Workflow");
        var job = await SeedScheduledJobAsync($"BusyJob_{Guid.CreateVersion7():N}");

        var dbContext = GetDbContext();

        dbContext.Set<WorkflowRun>().Add(new WorkflowRun
        {
            Id = Guid.CreateVersion7(),
            WorkflowId = workflow.Id,
            Status = WorkflowStatus.Running,
            StartTime = DateTime.UtcNow
        });

        await dbContext.SaveChangesAsync();

        var command = new UpdateWorkflowCommand
        {
            WorkflowId = workflow.Id,
            Steps = Updated<List<CreateWorkflowStepDto>>(
            [
                new CreateWorkflowStepDto { TempId = "s1", StepName = "New Step", NodeType = WorkflowNodeType.Task, JobId = job.Id, Order = 1 }
            ]),
            Edges = Updated(new List<CreateWorkflowEdgeDto>())
        };

        // Act
        var response = await client.PutAsJsonAsync("/api/v1/workflows/workflow", command);

        // Assert
        var result = await response.Content.ReadFromJsonAsync<Response<Guid>>();
        result!.IsSuccess.Should().BeTrue();

        var updated = await GetDbContext().Workflows.FindAsync(workflow.Id);
        updated!.Version.Should().Be(2);
        updated.Definition.Steps.Should().ContainSingle(s => s.StepName == "New Step");
        updated.Versions.Should().ContainSingle(v => v.Version == 1).Which.Steps.Should().ContainSingle(s => s.StepName == "Test Step");
    }

    [Fact]
    public async Task Draft_ShouldBePublishedComparedRestoredAndDiscarded()
    {
        await InitializeAsync();
        var client = await GetClient();
        var job = await SeedScheduledJobAsync($"DraftJob_{Guid.CreateVersion7():N}");

        var created = await (await client.PostAsJsonAsync("/api/v1/workflows/workflow", new CreateWorkflowCommand
        {
            Name = "Draft Workflow",
            Steps = [new CreateWorkflowStepDto { TempId = "a", Key = "a", StepName = "A", NodeType = WorkflowNodeType.Task, JobId = job.Id }],
        })).Content.ReadFromJsonAsync<Response<Guid>>();

        var stepId = (await GetDbContext().Workflows.FindAsync(created!.Data))!.Definition.Steps[0].Id.ToString();

        async Task<JsonElement> DataAsync(string url) => JsonDocument.Parse(await client.GetStringAsync(url)).RootElement.GetProperty("data");
        Task<JsonElement> DetailAsync() => DataAsync($"/api/v1/workflows/workflow?WorkflowId={created.Data}");
        Task<JsonElement> DiffAsync(string query = null) => DataAsync($"/api/v1/workflows/workflow/diff?WorkflowId={created.Data}{query}");

        async Task SaveDraftAsync(Guid? jobId)
        {
            var saved = await (await client.PutAsJsonAsync("/api/v1/workflows/workflow", new UpdateWorkflowCommand
            {
                WorkflowId = created.Data,
                Publish = false,
                Steps = Updated<List<CreateWorkflowStepDto>>(
                [
                    new() { TempId = stepId, Key = "a", StepName = "A2", NodeType = WorkflowNodeType.Task, JobId = job.Id },
                    new() { TempId = "b", Key = "b", StepName = "B", NodeType = WorkflowNodeType.Task, JobId = jobId },
                ]),
                Edges = Updated<List<CreateWorkflowEdgeDto>>([new() { SourceTempId = stepId, TargetTempId = "b" }]),
            })).Content.ReadFromJsonAsync<Response<Guid>>();

            saved!.IsSuccess.Should().BeTrue();
        }

        async Task<bool> PostAsync(string action, object body) => JsonDocument.Parse(await (await client.PostAsJsonAsync($"/api/v1/workflows/workflow/{action}", body)).Content.ReadAsStringAsync()).RootElement.GetProperty("isSuccess").GetBoolean();

        // A draft without a job can be saved, but not published.
        await SaveDraftAsync(null);
        (await PostAsync("publish", new { workflowId = created.Data })).Should().BeFalse();

        var detail = await DetailAsync();
        detail.GetProperty("version").GetInt32().Should().Be(1);
        detail.GetProperty("steps").GetArrayLength().Should().Be(1);
        detail.GetProperty("draft").GetProperty("steps").GetArrayLength().Should().Be(2);

        await SaveDraftAsync(job.Id);

        var diff = await DiffAsync();
        diff.GetProperty("steps").EnumerateArray().Select(s => $"{s.GetProperty("key")} {s.GetProperty("change")}").Should().BeEquivalentTo("a changed", "b added");
        diff.GetProperty("edges").EnumerateArray().Should().ContainSingle().Which.GetProperty("change").GetString().Should().Be("added");

        (await PostAsync("publish", new { workflowId = created.Data })).Should().BeTrue();

        detail = await DetailAsync();
        detail.GetProperty("version").GetInt32().Should().Be(2);
        detail.GetProperty("steps").GetArrayLength().Should().Be(2);
        detail.GetProperty("draft").ValueKind.Should().Be(JsonValueKind.Null);

        (await PostAsync("publish", new { workflowId = created.Data })).Should().BeFalse("there is no draft");

        // Version 1 goes to the draft; the published version stays until it is published.
        (await PostAsync("restore", new { workflowId = created.Data, version = 9 })).Should().BeFalse();
        (await PostAsync("restore", new { workflowId = created.Data, version = 1 })).Should().BeTrue();

        diff = await DiffAsync("&From=1&To=draft");
        diff.GetProperty("steps").GetArrayLength().Should().Be(0);
        (await DetailAsync()).GetProperty("version").GetInt32().Should().Be(2);

        (await client.DeleteAsync($"/api/v1/workflows/workflow/draft?WorkflowId={created.Data}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await DetailAsync()).GetProperty("draft").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Theory]
    [InlineData("Name", false)]
    [InlineData("CronExpression", false)]
    [InlineData("TimeZoneId", false)]
    [InlineData("OverlapPolicy", false)]
    [InlineData("MaxConcurrentRuns", false)]
    [InlineData("DeadlineSeconds", false)]
    [InlineData("ScheduleInput", false)]
    [InlineData("ExposeAsTool", false)]
    [InlineData("FailureStrategy", true)]
    [InlineData("MaxStepRetries", true)]
    [InlineData("MaxRetryAfter", true)]
    [InlineData("TimeoutSeconds", true)]
    public async Task UpdateWorkflow_ShouldCreateAVersion_OnlyForSettingsThatChangeWhatRunsDo(string field, bool versioned)
    {
        await InitializeAsync();
        var client = await GetClient();
        var workflow = await SeedWorkflowAsync($"Settings {field}");

        var command = new UpdateWorkflowCommand { WorkflowId = workflow.Id };

        switch (field)
        {
            case "Name": command.Name = Updated("Renamed"); break;
            case "CronExpression": command.CronExpression = Updated("0 0 * * * *"); break;
            case "TimeZoneId": command.TimeZoneId = Updated("Europe/Istanbul"); break;
            case "OverlapPolicy": command.OverlapPolicy = Updated(WorkflowOverlapPolicy.Skip); break;
            case "MaxConcurrentRuns": command.OverlapPolicy = Updated(WorkflowOverlapPolicy.Skip); command.MaxConcurrentRuns = Updated<int?>(2); break;
            case "DeadlineSeconds": command.DeadlineSeconds = Updated<int?>(600); break;
            case "ScheduleInput": command.ScheduleInput = Updated(JsonNode.Parse("""{"region":"eu"}""")); break;
            case "ExposeAsTool": command.ExposeAsTool = Updated(true); break;
            case "FailureStrategy": command.FailureStrategy = Updated(WorkflowFailureStrategy.ContinueOnFailure); break;
            case "MaxStepRetries": command.MaxStepRetries = Updated(5); break;
            case "MaxRetryAfter": command.MaxRetryAfter = Updated(120); break;
            case "TimeoutSeconds": command.TimeoutSeconds = Updated<int?>(60); break;
        }

        var response = await (await client.PutAsJsonAsync("/api/v1/workflows/workflow", command)).Content.ReadFromJsonAsync<Response<Guid>>();
        response!.IsSuccess.Should().BeTrue(string.Join(' ', response.Messages?.Select(m => m.Message) ?? []));

        var saved = await GetDbContext().Workflows.AsNoTracking().FirstAsync(w => w.Id == workflow.Id);

        // The value is applied either way.
        var applied = field switch
        {
            "Name" => saved.Name == "Renamed",
            "CronExpression" => saved.CronExpression == "0 0 * * * *",
            "TimeZoneId" => saved.TimeZoneId == "Europe/Istanbul",
            "OverlapPolicy" => saved.OverlapPolicy == WorkflowOverlapPolicy.Skip,
            "MaxConcurrentRuns" => saved.MaxConcurrentRuns == 2,
            "DeadlineSeconds" => saved.DeadlineSeconds == 600,
            "ScheduleInput" => saved.ScheduleInput != null && saved.ScheduleInput.Contains("eu"),
            "ExposeAsTool" => saved.ExposeAsTool,
            "FailureStrategy" => saved.FailureStrategy == WorkflowFailureStrategy.ContinueOnFailure,
            "MaxStepRetries" => saved.MaxStepRetries == 5,
            "MaxRetryAfter" => saved.MaxRetryAfter == 120,
            _ => saved.TimeoutSeconds == 60,
        };

        applied.Should().BeTrue();
        saved.Version.Should().Be(versioned ? 2 : 1);
        (saved.Versions ?? []).Should().HaveCount(versioned ? 1 : 0);
    }

    [Fact]
    public async Task Versions_ShouldNotHoldTheNameAndSchedule_AndRestoreShouldIgnoreThemInOlderVersions()
    {
        await InitializeAsync();
        var client = await GetClient();
        var workflow = await SeedWorkflowAsync("Current Name");
        var db = GetDbContext();
        var stored = await db.Workflows.FirstAsync(w => w.Id == workflow.Id);

        stored.CronExpression = "0 0 * * * *";
        stored.TimeZoneId = "Europe/Istanbul";
        stored.OverlapPolicy = WorkflowOverlapPolicy.Skip;
        stored.MaxConcurrentRuns = 1;
        stored.DeadlineSeconds = 300;
        stored.Version = 2;

        // A version written before these settings left versions: it holds other values for all of them.
        stored.Versions = [new WorkflowSnapshot
        {
            Id = workflow.Id,
            Version = 1,
            Name = "Old Name",
            FailureStrategy = stored.FailureStrategy,
            MaxStepRetries = stored.MaxStepRetries,
            MaxRetryAfter = stored.MaxRetryAfter,
            TimeoutSeconds = stored.TimeoutSeconds,
            CronExpression = "0 30 6 * * *",
            TimeZoneId = "America/New_York",
            OverlapPolicy = WorkflowOverlapPolicy.Allow,
            MaxConcurrentRuns = 9,
            DeadlineSeconds = 9,
            SchemaVersion = WorkflowDefinition.CurrentSchemaVersion,
            Steps = stored.Definition.Steps.ConvertAll(s => new WorkflowStepSnapshot { Id = s.Id, WorkflowId = workflow.Id, Key = s.Key, StepName = s.StepName, NodeType = s.NodeType, JobId = s.JobId, Order = s.Order }),
            Edges = [],
        }];

        db.Workflows.Update(stored);
        await db.SaveChangesAsync();

        async Task<JsonElement> DataAsync(string url) => JsonDocument.Parse(await client.GetStringAsync(url)).RootElement.GetProperty("data");
        async Task<bool> PostAsync(string action, object body) => JsonDocument.Parse(await (await client.PostAsJsonAsync($"/api/v1/workflows/workflow/{action}", body)).Content.ReadAsStringAsync()).RootElement.GetProperty("isSuccess").GetBoolean();

        // Comparing with the old version shows no settings: they are not part of a version.
        var raw = await client.GetStringAsync($"/api/v1/workflows/workflow/diff?WorkflowId={workflow.Id}&From=1&To=published");
        var diff = JsonDocument.Parse(raw).RootElement.GetProperty("data");
        diff.ValueKind.Should().Be(JsonValueKind.Object, raw);
        diff.GetProperty("settings").EnumerateArray().Select(f => f.GetProperty("field").GetString()).Should().BeEmpty();

        // A definition change makes a version, which does not store the name and schedule.
        var update = await (await client.PutAsJsonAsync("/api/v1/workflows/workflow", new UpdateWorkflowCommand
        {
            WorkflowId = workflow.Id,
            Notes = Updated(JsonNode.Parse("""[{"text":"new note","x":0,"y":0}]""").AsArray()),
        })).Content.ReadFromJsonAsync<Response<Guid>>();
        update!.IsSuccess.Should().BeTrue();

        var afterUpdate = await GetDbContext().Workflows.AsNoTracking().FirstAsync(w => w.Id == workflow.Id);
        afterUpdate.Versions.Select(v => v.Version).Should().BeEquivalentTo([1, 2], $"the workflow is at version {afterUpdate.Version}");
        var newVersion = afterUpdate.Versions.Single(v => v.Version == 2);
        newVersion.Name.Should().BeNull();
        newVersion.CronExpression.Should().BeNull();
        newVersion.TimeZoneId.Should().BeNull();
        newVersion.MaxConcurrentRuns.Should().BeNull();
        newVersion.DeadlineSeconds.Should().BeNull();
        newVersion.FailureStrategy.Should().Be(afterUpdate.FailureStrategy, "the failure strategy is still versioned");

        // Restoring and publishing the old version brings back its steps, not its name and schedule.
        (await PostAsync("restore", new { workflowId = workflow.Id, version = 1 })).Should().BeTrue();
        (await PostAsync("publish", new { workflowId = workflow.Id })).Should().BeTrue();

        var restored = await GetDbContext().Workflows.AsNoTracking().FirstAsync(w => w.Id == workflow.Id);
        (restored.Definition.Notes ?? []).Should().BeEmpty("the definition of version 1 is back");
        restored.Name.Should().Be("Current Name");
        restored.CronExpression.Should().Be("0 0 * * * *");
        restored.TimeZoneId.Should().Be("Europe/Istanbul");
        restored.OverlapPolicy.Should().Be(WorkflowOverlapPolicy.Skip);
        restored.MaxConcurrentRuns.Should().Be(1);
        restored.DeadlineSeconds.Should().Be(300);

        // The old version is still stored as it was.
        restored.Versions.Single(v => v.Version == 1).Name.Should().Be("Old Name");
    }

    [Fact]
    public async Task Publish_ShouldSaveLayoutChanges_WithoutANewVersion()
    {
        await InitializeAsync();
        var client = await GetClient();
        var job = await SeedScheduledJobAsync($"LayoutJob_{Guid.CreateVersion7():N}");

        // Created over the API, as the CLI or MCP do: no positions.
        var created = await (await client.PostAsJsonAsync("/api/v1/workflows/workflow", new CreateWorkflowCommand
        {
            Name = "Layout Workflow",
            Steps =
            [
                new CreateWorkflowStepDto { TempId = "a", Key = "a", StepName = "A", NodeType = WorkflowNodeType.Task, JobId = job.Id },
                new CreateWorkflowStepDto { TempId = "b", Key = "b", StepName = "B", NodeType = WorkflowNodeType.Task, JobId = job.Id },
            ],
            Edges = [new CreateWorkflowEdgeDto { SourceTempId = "a", TargetTempId = "b" }],
            Notes = JsonNode.Parse("""[{"text":"hi","x":0,"y":0,"width":200,"height":80}]""").AsArray(),
        })).Content.ReadFromJsonAsync<Response<Guid>>();
        created!.IsSuccess.Should().BeTrue();

        var stored = (await GetDbContext().Workflows.AsNoTracking().FirstAsync(w => w.Id == created.Data))!.Definition;
        var a = stored.Steps.Single(s => s.Key == "a").Id.ToString();
        var b = stored.Steps.Single(s => s.Key == "b").Id.ToString();

        UpdateWorkflowCommand Save(double x, double noteX, string noteText, bool publish) => new()
        {
            WorkflowId = created.Data,
            Publish = publish,
            Steps = Updated<List<CreateWorkflowStepDto>>(
            [
                new() { TempId = a, Key = "a", StepName = "A", NodeType = WorkflowNodeType.Task, JobId = job.Id, PositionX = x, PositionY = 40 },
                new() { TempId = b, Key = "b", StepName = "B", NodeType = WorkflowNodeType.Task, JobId = job.Id, PositionX = x + 300, PositionY = 40 },
            ]),
            Edges = Updated<List<CreateWorkflowEdgeDto>>([new() { SourceTempId = a, TargetTempId = b }]),
            Notes = Updated(JsonNode.Parse($$"""[{"text":"{{noteText}}","x":{{noteX}},"y":0,"width":200,"height":80}]""").AsArray()),
        };

        async Task<Workflow> SendAsync(UpdateWorkflowCommand command)
        {
            var response = await (await client.PutAsJsonAsync("/api/v1/workflows/workflow", command)).Content.ReadFromJsonAsync<Response<Guid>>();
            response!.IsSuccess.Should().BeTrue();

            return await GetDbContext().Workflows.AsNoTracking().FirstAsync(w => w.Id == created.Data);
        }

        async Task<Workflow> PublishAsync()
        {
            var response = JsonDocument.Parse(await (await client.PostAsJsonAsync("/api/v1/workflows/workflow/publish", new { workflowId = created.Data })).Content.ReadAsStringAsync()).RootElement;
            response.GetProperty("isSuccess").GetBoolean().Should().BeTrue();

            return await GetDbContext().Workflows.AsNoTracking().FirstAsync(w => w.Id == created.Data);
        }

        // The builder lays the steps out and moves the note, saves a draft and publishes it, as on the first save.
        await SendAsync(Save(40, 25, "hi", publish: false));
        var published = await PublishAsync();

        published.Version.Should().Be(1, "only the layout changed");
        published.Versions.Should().BeNullOrEmpty();
        published.DraftDefinition.Should().BeNull();
        published.Definition.Steps.Single(s => s.Key == "a").PositionX.Should().Be(40, "the layout is saved");
        published.Definition.Notes[0]!["x"]!.GetValue<double>().Should().Be(25);

        // Saved and published at once.
        var moved = await SendAsync(Save(90, 60, "hi", publish: true));

        moved.Version.Should().Be(1);
        moved.Definition.Steps.Single(s => s.Key == "b").PositionX.Should().Be(390);

        // What a version is about still makes one.
        (await SendAsync(Save(90, 60, "changed", publish: true))).Version.Should().Be(2, "the text of a note changed");
    }

    [Fact]
    public async Task Notes_ShouldBeKeptAsTheyAre_AndAnEmptyListIsNoChange()
    {
        await InitializeAsync();
        var client = await GetClient();
        var workflow = await SeedWorkflowAsync("Notes Workflow");

        async Task<int> SaveAsync(string notes)
        {
            var response = await client.PutAsJsonAsync("/api/v1/workflows/workflow", new UpdateWorkflowCommand { WorkflowId = workflow.Id, Notes = Updated(JsonNode.Parse(notes).AsArray()) });

            (await response.Content.ReadFromJsonAsync<Response<Guid>>())!.IsSuccess.Should().BeTrue();

            return (await GetDbContext().Workflows.FindAsync(workflow.Id))!.Version;
        }

        (await SaveAsync("[]")).Should().Be(1);
        (await SaveAsync("""[{"text":"hi","x":1.5,"y":2,"width":200,"height":80,"color":"red"}]""")).Should().Be(2);
        (await SaveAsync("""[{"text":"hi","x":1.5,"y":2,"width":200,"height":80,"color":"red"}]""")).Should().Be(2);

        var trigger = await (await client.PostAsJsonAsync("/api/v1/workflows/workflow/trigger", new { workflowId = workflow.Id })).Content.ReadFromJsonAsync<Response<TriggerWorkflowResponse>>();
        var run = JsonDocument.Parse(await client.GetStringAsync($"/api/v1/workflows/runs/run?RunId={trigger!.Data.Id}")).RootElement.GetProperty("data");

        run.GetProperty("notes")[0].GetProperty("color").GetString().Should().Be("red");
        run.GetProperty("notes")[0].GetProperty("x").GetDouble().Should().Be(1.5);

        (await SaveAsync("[]")).Should().Be(3);
    }

    [Fact]
    public async Task GetWorkflows_ShouldIncludeRecentRunsAndTheNextRun()
    {
        await InitializeAsync();
        var client = await GetClient();
        var scheduled = await SeedWorkflowAsync("ListRuns A");
        var cron = await SeedWorkflowAsync("ListRuns B");
        var idle = await SeedWorkflowAsync("ListRuns C", isActive: false);
        var now = DateTime.UtcNow;
        var db = GetDbContext();

        for (var i = 1; i <= 25; i++)
            db.WorkflowRuns.Add(new WorkflowRun { Id = Guid.CreateVersion7(), WorkflowId = scheduled.Id, Status = WorkflowStatus.Completed, StartTime = now.AddMinutes(-i), CreatedAt = now.AddMinutes(-i), DurationMs = i <= 20 ? 100 : 9000 });

        db.WorkflowRuns.Add(new WorkflowRun { Id = Guid.CreateVersion7(), WorkflowId = scheduled.Id, Status = WorkflowStatus.Pending, CreatedAt = now, ScheduledAt = now.AddHours(2) });
        db.WorkflowRuns.Add(new WorkflowRun { Id = Guid.CreateVersion7(), WorkflowId = cron.Id, Status = WorkflowStatus.Pending, CreatedAt = now, ScheduledAt = now.AddYears(2) });
        await db.SaveChangesAsync();
        await db.Workflows.Where(w => w.Id == cron.Id || w.Id == idle.Id).ExecuteUpdateAsync(s => s.SetProperty(w => w.CronExpression, "0 0 * * * *").SetProperty(w => w.LastScheduledRunAt, now));

        var response = await client.PatchAsJsonAsync("/api/v1/workflows", new { pageNumber = 1, rowCount = 50, searchTerm = "ListRuns" });
        var rows = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("data").EnumerateArray().ToDictionary(r => r.GetProperty("id").GetGuid());

        var first = rows[scheduled.Id];
        first.GetProperty("recentRuns").GetArrayLength().Should().Be(20);
        first.GetProperty("recentRuns")[0].GetProperty("status").GetInt32().Should().Be((int)WorkflowStatus.Completed);
        first.GetProperty("recentRuns")[0].GetProperty("startTime").GetDateTime().Should().BeCloseTo(now.AddMinutes(-1), TimeSpan.FromSeconds(1));
        first.GetProperty("averageDurationMs").GetInt64().Should().Be(100);
        first.GetProperty("nextRunAt").GetDateTime().Should().BeCloseTo(now.AddHours(2), TimeSpan.FromSeconds(1));

        rows[cron.Id].GetProperty("recentRuns").GetArrayLength().Should().Be(0);
        rows[cron.Id].GetProperty("nextRunAt").GetDateTime().Should().BeCloseTo(now, TimeSpan.FromHours(1));
        rows[idle.Id].GetProperty("nextRunAt").ValueKind.Should().Be(JsonValueKind.Null);
    }

    private async Task<HttpClient> GetClient()
    {
        var client = _factory.CreateClient();

        // Seed root user if not exists
        await SeedRootUserAndSuperAdminRoleAsync();

        // Login to get auth token
        await client.LoginAsync();

        return client;
    }

    private async Task<Workflow> SeedWorkflowAsync(string name, bool isActive = true, WorkflowFailureStrategy strategy = WorkflowFailureStrategy.StopOnFirstFailure)
    {
        var dbContext = GetDbContext();

        var job = await SeedScheduledJobAsync($"WorkflowJob_{Guid.CreateVersion7():N}");

        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            Name = name,
            Description = $"Test workflow: {name}",
            IsActive = isActive,
            FailureStrategy = strategy,
            MaxStepRetries = 3,
            TimeoutSeconds = 3600,
            Version = 1,
            Tags = "test",
            Definition = new WorkflowDefinition
            {
                Steps =
                [
                    new WorkflowStepDefinition
                    {
                        Id = Guid.CreateVersion7(),
                        StepName = "Test Step",
                        NodeType = WorkflowNodeType.Task,
                        JobId = job.Id,
                        Order = 1
                    }
                ],
                Edges = []
            }
        };

        dbContext.Workflows.Add(workflow);
        await dbContext.SaveChangesAsync();

        return workflow;
    }

    private async Task<WorkflowRun> SeedWorkflowRunAsync(Guid workflowId, WorkflowStatus status)
    {
        var dbContext = GetDbContext();

        var run = new WorkflowRun
        {
            Id = Guid.CreateVersion7(),
            WorkflowId = workflowId,
            Status = status,
            TriggerReason = "Test run",
            StartTime = status != WorkflowStatus.Pending ? DateTime.UtcNow.AddMinutes(-10) : null,
            EndTime = status == WorkflowStatus.Completed || status == WorkflowStatus.Failed || status == WorkflowStatus.Cancelled ? DateTime.UtcNow : null
        };

        if (run.StartTime.HasValue && run.EndTime.HasValue)
            run.DurationMs = (int)(run.EndTime.Value - run.StartTime.Value).TotalMilliseconds;

        dbContext.WorkflowRuns.Add(run);
        await dbContext.SaveChangesAsync();

        return run;
    }
}
