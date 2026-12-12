using FluentAssertions;
using Milvaion.Application.Dtos.WorkflowDtos;
using Milvaion.Application.Features.Workflows.CreateWorkflow;
using Milvaion.Application.Features.Workflows.UpdateWorkflow;
using Milvaion.Application.Utils.Constants;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.IntegrationTests.BackgroundServices;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Types.Structs;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.ControllersTests;

/// <summary>
/// Agent and knowledge nodes name an AI connection and knowledge bases; a workflow that names ones the project does not
/// have is not saved, instead of failing when the node runs.
/// </summary>
[Collection(nameof(MilvaionTestCollection))]
public class WorkflowAiReferenceTests(CustomWebApplicationFactory factory, ITestOutputHelper output) : BackgroundServiceTestBase(factory, output)
{
    private const string _url = "/api/v1/workflows/workflow";

    [Fact]
    public async Task Create_ShouldRefuseAMissingConnectionOrKnowledgeBase_AndSaveWhenTheyExist()
    {
        await InitializeAsync();
        var client = await GetClient();

        var refused = await (await client.PostAsJsonAsync(_url, Command("ghost", "no-such-base", "no-such-base"))).Content.ReadFromJsonAsync<Response<Guid>>();

        refused!.IsSuccess.Should().BeFalse();
        refused.Messages.Select(m => m.Message).Should().ContainSingle()
               .Which.Should().Contain("Step 'Agent': The project has no AI connection 'ghost'.")
               .And.Contain("Step 'Agent', tool 'search': The project has no knowledge base 'no-such-base'.")
               .And.Contain("Step 'Search': The project has no knowledge base 'no-such-base'.");

        await SeedAsync();

        var saved = await (await client.PostAsJsonAsync(_url, Command("Docs-AI", "handbook", "{{ input.base }}"))).Content.ReadFromJsonAsync<Response<Guid>>();

        saved!.IsSuccess.Should().BeTrue("the connection is found in any case, and an expression is decided when the node runs: {0}", string.Join(' ', saved.Messages.Select(m => m.Message)));
    }

    [Fact]
    public async Task Update_ShouldCheckOnlyTheStepsThatChanged()
    {
        await InitializeAsync();
        var client = await GetClient();
        await SeedAsync();

        var created = await (await client.PostAsJsonAsync(_url, Command("docs-ai", "handbook", "handbook"))).Content.ReadFromJsonAsync<Response<Guid>>();
        created!.IsSuccess.Should().BeTrue();

        // The connection goes away after the workflow was saved.
        var db = GetDbContext();
        db.AiConnections.RemoveRange(db.AiConnections.Where(c => c.Name == "docs-ai"));
        await db.SaveChangesAsync();

        var detail = await GetDbContext().Workflows.FindAsync(created.Data);
        var steps = detail!.Definition.Steps.Select(s => new CreateWorkflowStepDto
        {
            TempId = s.Id.ToString(),
            Key = s.Key,
            StepName = s.StepName,
            NodeType = s.NodeType,
            Order = s.Order,
            Config = s.Config,
            Input = s.Input,
        }).ToList();

        var edges = new List<CreateWorkflowEdgeDto>();

        // Another step is renamed: the agent is not changed, so the missing connection does not stop the save.
        steps.Single(s => s.Key == "search").StepName = "Search the handbook";

        var unchanged = await Update(client, created.Data, steps, edges);
        unchanged.IsSuccess.Should().BeTrue(string.Join(' ', unchanged.Messages.Select(m => m.Message)));

        // The agent itself is changed: now its connection is checked.
        steps.Single(s => s.Key == "agent").Config!["instructions"] = "Answer in one sentence.";

        var changed = await Update(client, created.Data, steps, edges);
        changed.IsSuccess.Should().BeFalse();
        changed.Messages.Select(m => m.Message).Should().ContainSingle().Which.Should().Contain("no AI connection 'docs-ai'");
    }

    private async Task<HttpClient> GetClient()
    {
        var client = _factory.CreateClient();
        await SeedRootUserAndSuperAdminRoleAsync();
        await client.LoginAsync();
        return client;
    }

    private static async Task<Response<Guid>> Update(HttpClient client, Guid workflowId, List<CreateWorkflowStepDto> steps, List<CreateWorkflowEdgeDto> edges)
    {
        var command = new UpdateWorkflowCommand
        {
            WorkflowId = workflowId,
            Steps = new UpdateProperty<List<CreateWorkflowStepDto>> { Value = steps, IsUpdated = true },
            Edges = new UpdateProperty<List<CreateWorkflowEdgeDto>> { Value = edges, IsUpdated = true },
        };

        return (await (await client.PutAsJsonAsync(_url, command)).Content.ReadFromJsonAsync<Response<Guid>>())!;
    }

    private async Task SeedAsync()
    {
        var db = GetDbContext();

        db.AiConnections.Add(new AiConnection { Id = Guid.CreateVersion7(), ProjectId = ProjectDefaults.DefaultProjectId, Name = "docs-ai", Provider = AiConnectionProvider.Anthropic, DefaultModel = "m", SecretName = "k" });
        db.KnowledgeBases.Add(new KnowledgeBase { Id = Guid.CreateVersion7(), ProjectId = ProjectDefaults.DefaultProjectId, Name = "handbook", ConnectionName = "docs-ai", EmbeddingModel = "e" });

        await db.SaveChangesAsync();
    }

    private static CreateWorkflowCommand Command(string connection, string agentBase, string searchBase) => new()
    {
        Name = $"AI references {Guid.CreateVersion7():N}",
        Steps =
        [
            new CreateWorkflowStepDto
            {
                TempId = "agent",
                Key = "agent",
                StepName = "Agent",
                NodeType = WorkflowNodeType.Agent,
                Order = 1,
                Config = new JsonObject
                {
                    ["connection"] = connection,
                    ["instructions"] = "Answer the question.",
                    ["tools"] = new JsonArray(new JsonObject { ["kind"] = "KnowledgeBase", ["name"] = "search", ["knowledgeBase"] = agentBase })
                }
            },
            new CreateWorkflowStepDto
            {
                TempId = "search",
                Key = "search",
                StepName = "Search",
                NodeType = WorkflowNodeType.Knowledge,
                Order = 2,
                Config = new JsonObject { ["operation"] = "search", ["knowledgeBase"] = searchBase, ["query"] = "x" }
            }
        ],
        Edges = []
    };
}
