using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Milvaion.Infrastructure.Persistence;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.BackgroundServices;

/// <summary>
/// The upgrade of stored version 1 workflow definitions when the API starts.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class WorkflowDefinitionUpgradeTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : BackgroundServiceTestBase(factory, output)
{
    [Fact]
    public async Task UpgradeWorkflowDefinitions_ShouldStoreTheCurrentShapeOnce()
    {
        await InitializeAsync();

        var loadId = Guid.CreateVersion7();
        var gateId = Guid.CreateVersion7();
        var sendId = Guid.CreateVersion7();

        var old = new Workflow { Id = Guid.CreateVersion7(), Name = "Old", Version = 2, IsActive = false };
        var current = new Workflow
        {
            Id = Guid.CreateVersion7(),
            Name = "Current",
            IsActive = false,
            Definition = new WorkflowDefinition { SchemaVersion = WorkflowDefinition.CurrentSchemaVersion, Steps = [new() { Id = Guid.CreateVersion7(), Key = "mine", StepName = "Other name" }] },
        };

        var dbContext = GetDbContext();
        dbContext.Workflows.AddRange(old, current);
        await dbContext.SaveChangesAsync();

        // What 1.6 wrote: no SchemaVersion, no keys.
        var steps = $$"""
            [{"Id":"{{loadId}}","NodeType":0,"JobId":"{{Guid.CreateVersion7()}}","StepName":"Load data","Order":1,"NodeConfigJson":null,"DataMappings":null,"DelaySeconds":5,"JobDataOverride":"{}","PositionX":1.5,"PositionY":null},
             {"Id":"{{gateId}}","NodeType":1,"JobId":null,"StepName":"Gate","Order":2,"NodeConfigJson":"{\"expression\":\"{{loadId}}:$.count > 1 && @status == 'Completed'\"}","DataMappings":null,"DelaySeconds":0,"JobDataOverride":null},
             {"Id":"{{sendId}}","NodeType":0,"JobId":"{{Guid.CreateVersion7()}}","StepName":"Send","Order":3,"NodeConfigJson":null,"DataMappings":"{\"{{loadId}}:total\":\"amount\"}","DelaySeconds":0,"JobDataOverride":"{\"text\":\"Hi @@name\"}"}]
            """.Replace("@@name", "{{ name }}");
        var edges = $$"""
            [{"SourceStepId":"{{loadId}}","TargetStepId":"{{gateId}}","SourcePort":null,"TargetPort":null,"Label":null,"Order":1,"EdgeConfigJson":null},
             {"SourceStepId":"{{gateId}}","TargetStepId":"{{sendId}}","SourcePort":"true","TargetPort":null,"Label":"yes","Order":2,"EdgeConfigJson":null}]
            """;
        var definition = $$"""{"Steps":{{steps}},"Edges":{{edges}}}""";
        var versions = $$"""[{"Id":"{{old.Id}}","Name":"Old","Version":1,"MaxRetryAfter":10,"Steps":{{steps.Replace("\"NodeType\":0,", "\"NodeType\":0,\"JobName\":\"Job\",\"JobVersion\":3,")}},"Edges":{{edges}}}]""";

        (await dbContext.Database.ExecuteSqlAsync($"""UPDATE "Workflows" SET "Definition" = {definition}::jsonb, "Versions" = {versions}::jsonb WHERE "Id" = {old.Id}""")).Should().Be(1);

        var currentBefore = await ReadAsync(current.Id);

        await new DatabaseMigrator(_serviceProvider).UpgradeWorkflowDefinitionsAsync();

        var first = await ReadAsync(old.Id);

        first.Definition.Should().Contain("\"SchemaVersion\": 2").And.NotContain("NodeConfigJson");
        first.Versions.Should().Contain("\"SchemaVersion\": 2").And.NotContain("NodeConfigJson");

        var stored = await GetDbContext().Workflows.AsNoTracking().FirstAsync(w => w.Id == old.Id);

        stored.Version.Should().Be(2, "the upgrade is not an edit");

        foreach (var upgraded in new[] { stored.Definition.Steps.Select(s => (s.Key, s.Config, s.Input, s.DataMappings, s.DelaySeconds)).ToList(), stored.Versions.Single().Steps.Select(s => (s.Key, s.Config, s.Input, s.DataMappings, s.DelaySeconds)).ToList() })
        {
            upgraded.Select(s => s.Key).Should().Equal("load_data", "gate", "send");
            upgraded[0].DelaySeconds.Should().Be(5);
            upgraded[0].Input.Should().BeNull();
            upgraded[1].Config["expression"].GetValue<string>().Should().StartWith("{{ ").And.Contain("steps.load_data.result['count']").And.Contain("steps.load_data.status == 'Completed'");
            upgraded[2].Input["amount"].GetValue<string>().Should().Be("{{ steps.load_data.result['total'] }}");
            upgraded[2].Input["text"].GetValue<string>().Should().Be("Hi {{ '{{' }} name }}");
            upgraded[2].DataMappings.Should().Contain("amount");
        }

        stored.Definition.Edges.Select(e => e.SourcePort).Should().Equal(new[] { null, "true" });
        stored.Versions.Single().Steps[0].JobName.Should().Be("Job");
        stored.Versions.Single().Steps[0].JobVersion.Should().Be(3);

        // The second start finds nothing to do, and a current definition is never touched.
        (await new DatabaseMigrator(_serviceProvider).UpgradeWorkflowDefinitionsAsync()).Should().Be(0);
        (await ReadAsync(old.Id)).Should().Be(first);
        (await ReadAsync(current.Id)).Should().Be(currentBefore);
    }

    private async Task<StoredWorkflow> ReadAsync(Guid id)
        => await GetDbContext().Database.SqlQuery<StoredWorkflow>($"""SELECT "Definition"::text AS "Definition", "Versions"::text AS "Versions" FROM "Workflows" WHERE "Id" = {id}""").SingleAsync();

    private sealed record StoredWorkflow
    {
        public string Definition { get; init; }
        public string Versions { get; init; }
    }
}
