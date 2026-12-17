using FluentAssertions;
using Fulow.Application.Features.Ai.Assistant;
using Fulow.Application.Interfaces.Ai;
using Xunit;

namespace Fulow.UnitTests.ApplicationTests;

[Trait("Application Unit Tests", "The tools the assistant's model gets.")]
public class AssistantToolCatalogTests
{
    private static AssistantTool Tool(string name, string description = "Does it.", bool readOnly = true, string schema = """{"type":"object","properties":{"id":{"type":"string"},"note":{"type":"string"}},"required":["id"]}""")
        => new(name, description, schema, readOnly);

    private static readonly List<AssistantTool> _all =
    [
        Tool("get_job", "Reads a job."),
        Tool("list_jobs", "Lists jobs."),
        Tool("create_job", "Creates a job with a cron schedule.", false),
        Tool("trigger_job", "Starts a job now.", false),
        Tool("set_kv_entry", "Writes a value to the key-value store.", false),
        Tool("list_exclusion_calendars", "Lists the calendars of days on which jobs do not run."),
        Tool("get_resource_usage", "Memory and CPU of the API process."),
    ];

    [Fact]
    public void ForCall_ShouldSendTheCoreSetTheLoadedToolsAndTheFinder_InNameOrder()
    {
        var names = AssistantToolCatalog.ForCall(_all, ["trigger_job"]).Select(t => t.Name).ToList();

        names.Should().Equal("find_tools", "get_job", "list_jobs", "trigger_job");
    }

    [Fact]
    public void Finder_ShouldNameEveryToolThatIsNotSent()
    {
        var finder = AssistantToolCatalog.ForCall(_all, []).Single(t => t.Name == AssistantToolCatalog.FindTool);

        finder.IsReadOnly.Should().BeTrue();
        finder.Description.Should().Contain("create_job").And.Contain("set_kv_entry").And.Contain("get_resource_usage").And.NotContain("list_jobs,");
    }

    [Fact]
    public void Search_ShouldFindExactNamesFirst()
    {
        var found = AssistantToolCatalog.Search(_all, ["set_kv_entry", "nope"], "job");

        found[0].Name.Should().Be("set_kv_entry");
        found.Select(t => t.Name).Should().Contain("create_job").And.NotContain("find_tools");
    }

    [Theory]
    [InlineData("start a job right now", "trigger_job")]
    [InlineData("holidays", "list_exclusion_calendars")]
    [InlineData("store a value", "set_kv_entry")]
    [InlineData("how much memory", "get_resource_usage")]
    public void Search_ShouldUnderstandTheUsersWords(string query, string expected)
        => AssistantToolCatalog.Search(_all, null, query).First().Name.Should().Be(expected);

    [Fact]
    public void Describe_ShouldGiveWhatTheToolsDoAndTheirArguments()
    {
        var text = AssistantToolCatalog.Describe([_all[2]], ["nope"]);

        text.Should().Contain("create_job (runs after the user confirms): Creates a job").And.Contain("arguments: id, note?").And.Contain("No tool is called nope.");
    }

    [Fact]
    public void Describe_ShouldPointToTheList_WhenNothingIsFound()
        => AssistantToolCatalog.Describe([], []).Should().Contain("description");

    [Fact]
    public void ReadArguments_ShouldTolerateNonsense()
    {
        var nonsense = AssistantToolCatalog.ReadArguments("not json");

        nonsense.Names.Should().BeEmpty();
        nonsense.Query.Should().BeNull();

        var (names, query) = AssistantToolCatalog.ReadArguments("""{"names":["a",1,"b"],"query":"x"}""");

        names.Should().Equal("a", "b");
        query.Should().Be("x");
    }

    [Fact]
    public void JoinAndSplit_ShouldRoundTrip()
        => AssistantToolCatalog.Split(AssistantToolCatalog.Join(["b", "a", "b"])).Should().Equal("a", "b");
}
