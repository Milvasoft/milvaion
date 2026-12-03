using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Milvaion.Application.Features.Projects;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Application.Utils.Projects;
using Milvaion.Domain.JsonModels;
using Milvaion.Infrastructure.Services.Projects;
using Moq;

namespace Milvaion.UnitTests.InfrastructureTests.Projects;

/// <summary>
/// Slugs, the projects switch and the project mappings of identity providers.
/// </summary>
[Trait("Category", "Unit")]
public class ProjectManagementRulesTests
{
    [Theory]
    [InlineData("retail", true)]
    [InlineData("eu-payments-2", true)]
    [InlineData("ab", true)]
    [InlineData("a", false)]
    [InlineData("Retail", false)]
    [InlineData("-retail", false)]
    [InlineData("retail-", false)]
    [InlineData("re--tail", false)]
    [InlineData("re tail", false)]
    [InlineData("all", false)]
    [InlineData("", false)]
    public void Slug_IsChecked(string slug, bool valid) => (ProjectRules.CheckSlug(slug) is null).Should().Be(valid);

    [Fact]
    public void Slug_IsSuggestedFromTheName() => ProjectRules.SuggestSlug("  Retail & E-Commerce (EU) ").Should().Be("retail-e-commerce-eu");

    private static ProjectsFeature Feature(bool? configured, bool setting)
    {
        var options = Mock.Of<IOptionsMonitor<ProjectsOptions>>(o => o.CurrentValue == new ProjectsOptions { Enabled = configured });
        var settings = Mock.Of<ISettingsProvider>(s => s.Current == new AppSettingsDocument { Projects = new ProjectsSettings { Enabled = setting } });

        return new ProjectsFeature(options, settings, Mock.Of<IServiceScopeFactory>(), NullLogger<ProjectsFeature>.Instance);
    }

    [Theory]
    [InlineData(null, false, false, ProjectsSwitchSource.Default)]
    [InlineData(null, true, true, ProjectsSwitchSource.Settings)]
    [InlineData(true, false, true, ProjectsSwitchSource.Configuration)]
    [InlineData(false, true, false, ProjectsSwitchSource.Configuration)]
    public void ConfigurationWins_OverTheSwitchInSettings(bool? configured, bool setting, bool enabled, ProjectsSwitchSource source)
    {
        var feature = Feature(configured, setting);

        feature.Enabled.Should().Be(enabled);
        feature.Source.Should().Be(source);
    }

    [Fact]
    public void WhileProjectsAreOff_TheFilterStays_WhenOtherProjectsMayExist()
    {
        var feature = new Mock<IProjectsFeature>();
        feature.SetupGet(f => f.Enabled).Returns(false);
        feature.SetupGet(f => f.OnlyDefaultProjectExists).Returns(false);

        var http = new DefaultHttpContext();
        http.Items[ProjectResolution.ItemKey] = new ProjectResolution(1, "default", false);

        var context = new ProjectContext(new HttpContextAccessor { HttpContext = http }, Mock.Of<IOptionsMonitor<ProjectsOptions>>(o => o.CurrentValue == new ProjectsOptions()), feature.Object);

        context.BypassFilter.Should().BeFalse("rows of other projects must not show in the Default project while projects are off");
        context.ProjectId.Should().Be(1);

        feature.SetupGet(f => f.OnlyDefaultProjectExists).Returns(true);

        context.BypassFilter.Should().BeTrue();
    }

    [Fact]
    public void ProjectMappings_GrantMemberships_AndAreNotMirrored()
    {
        var oidc = new OidcOptions
        {
            RoleMappings = new() { ["admins"] = "Operators" },
            ProjectMappings = new() { ["retail-devs"] = "retail:Project Editor, *:Project Viewer", ["broken"] = "no-colon" }
        };

        var (mirrored, local) = oidc.ResolveRoles(["admins", "retail-devs", "other"]);

        mirrored.Should().BeEquivalentTo(["other"]);
        local.Should().BeEquivalentTo(["Operators"]);

        oidc.ResolveProjects(["retail-devs", "broken"]).Should().BeEquivalentTo([new ProjectGrant("retail", "Project Editor"), new ProjectGrant("*", "Project Viewer")]);
        oidc.ResolveProjects(["other"]).Should().BeEmpty();
    }

    [Fact]
    public void ProjectMappings_SurviveTheRoundTripBetweenPanelAndOptions()
    {
        var mappings = RoleMappingResolver.ToList(new() { ["admins"] = "Operators" }, new() { ["admins"] = "retail:Project Owner", ["viewers"] = "*:Project Viewer" });

        mappings.Should().HaveCount(2);
        mappings.Single(m => m.ProviderRole == "admins").Projects.Should().ContainSingle(p => p.Project == "retail" && p.Role == "Project Owner");

        RoleMappingResolver.ToProjectDictionary(mappings).Should().BeEquivalentTo(new Dictionary<string, string> { ["admins"] = "retail:Project Owner", ["viewers"] = "*:Project Viewer" });
        RoleMappingResolver.ToDictionary(mappings).Should().BeEquivalentTo(new Dictionary<string, string> { ["admins"] = "Operators" });
    }
}
