using FluentAssertions;
using Milvaion.Application.Features.Apps;
using Milvaion.Application.GitSync;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.GitSync;

[Trait("Application Unit Tests", "Apps in Git sync.")]
public class GitOpsAppsTests
{
    private static readonly Guid _workflow = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static MilvaionApp App(string name, AppAccess access = AppAccess.Roles)
    {
        var page = AppDefinition.Parse(JsonNode.Parse($$"""
            { "components": [
              { "id": "refund", "type": "form", "workflowId": "{{_workflow}}", "label": "Send", "width": 6 },
              { "id": "recent", "type": "runs", "workflowId": "{{_workflow}}", "limit": 5, "width": 6 }
            ] }
            """), out _);

        return new MilvaionApp
        {
            Id = Guid.NewGuid(),
            Name = name,
            Description = "Refunds desk",
            Access = access,
            IsPublished = true,
            TokenHash = "never-in-the-file",
            Definition = page.ToJson(),
            Settings = new AppSettings { Roles = ["Support"], AllowedOrigins = ["https://intranet.example.com"] }.ToJson(),
        };
    }

    [Fact]
    public void App_ShouldGetItsOwnFolder_AndLeaveTheAddressOut()
    {
        var snapshot = GitOpsFormat.FromProject([], [], [], apps: [App("Refunds")]);
        var files = GitOpsFormat.ToFiles(snapshot);

        files.Select(f => f.Path).Should().Equal("milvaion.json", "apps/refunds.json");
        files[1].Content.Should().NotContain("never-in-the-file").And.NotContainEquivalentOf("token");
    }

    [Fact]
    public void App_ShouldReadBackWithTheSameHash()
    {
        var app = App("Refunds");
        var snapshot = GitOpsFormat.FromProject([], [], [], apps: [app]);

        var read = GitOpsFormat.Read(GitOpsFormat.ToFiles(snapshot));

        read.Errors.Should().BeEmpty();
        read.Items[$"app:{app.Id}"].Hash.Should().Be(snapshot.Items[$"app:{app.Id}"].Hash);

        var spec = (GitAppSpec)read.Items[$"app:{app.Id}"].Spec;
        spec.Access.Should().Be(AppAccess.Roles);
        spec.Roles.Should().Equal("Support");
        spec.Definition.Components.Should().HaveCount(2);
    }

    [Theory]
    [InlineData("""{ "name": "" }""", "name")]
    [InlineData("""{ "name": "A", "access": "Roles" }""", "role")]
    [InlineData("""{ "name": "A", "definition": { "components": [ { "id": "x", "type": "nope" } ] } }""", "type")]
    [InlineData("""{ "name": "A", "allowedOrigins": ["not a site"] }""", "origins")]
    public void BadFile_ShouldBeRefused(string content, string hint)
    {
        var read = GitOpsFormat.Read([new GitOpsFile("apps/a.json", content)]);

        read.Items.Should().BeEmpty();
        read.Errors.Should().ContainSingle().Which.Should().StartWith("apps/a.json:").And.ContainEquivalentOf(hint);
    }

    [Fact]
    public void App_ShouldNotBeCreated_WhenItsWorkflowIsNowhere()
    {
        var app = App("Refunds");
        var repository = GitOpsFormat.Read(GitOpsFormat.ToFiles(GitOpsFormat.FromProject([], [], [], apps: [app])));

        var plan = GitOpsPlanner.Plan(repository, GitOpsFormat.FromProject([], [], []), null, GitConflictPolicy.Manual, false);

        var item = plan.Items.Single(i => i.Kind == GitItemKind.App);
        item.Action.Should().Be(GitSyncAction.Create);
        item.Selected.Should().BeFalse();
        item.Note.Should().Contain(_workflow.ToString());
    }

    [Fact]
    public void Apps_ShouldBeAppliedAfterTheirWorkflows()
    {
        var workflow = new Workflow { Id = _workflow, Name = "Refund" };
        var app = App("Refunds");
        var repository = GitOpsFormat.Read(GitOpsFormat.ToFiles(GitOpsFormat.FromProject([], [workflow], [], apps: [app])));

        var plan = GitOpsPlanner.Plan(repository, GitOpsFormat.FromProject([], [], []), null, GitConflictPolicy.Manual, false);
        var order = GitOpsPlanner.ItemsToApply(plan, null).Select(i => i.Kind).ToList();

        plan.Items.Should().OnlyContain(i => i.Selected);
        order.Should().Equal(GitItemKind.Workflow, GitItemKind.App);
    }
}
