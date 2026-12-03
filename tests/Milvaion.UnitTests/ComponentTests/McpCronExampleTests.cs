using FluentAssertions;
using Milvaion.Application.Utils.Scheduling;
using ModelContextProtocol.Server;
using System.ComponentModel;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Milvaion.UnitTests.ComponentTests;

/// <summary>
/// The cron examples in the MCP tool descriptions are what a model copies. They must be expressions the API accepts:
/// six fields, seconds first. create_job used to show a five-field example the API rejects.
/// </summary>
[Trait("Component Unit Tests", "Cron examples in MCP tool descriptions parse.")]
public class McpCronExampleTests
{
    // A quoted run of 5 to 7 space separated cron-like tokens, e.g. '0 0 9 * * MON'.
    private static readonly Regex _quotedCron = new(@"'((?:[0-9*/,?LW#A-Z\-]+ ){4,6}[0-9*/,?LW#A-Z\-]+)'", RegexOptions.Compiled);

    public static TheoryData<string, string> Examples()
    {
        var data = new TheoryData<string, string>();
        var tools = typeof(Milvaion.Api.AppStartup.McpExtensions).Assembly.GetTypes()
                                                                     .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
                                                                     .Where(m => m.GetCustomAttribute<McpServerToolAttribute>() != null);

        foreach (var tool in tools)
        {
            var texts = tool.GetParameters().Select(p => p.GetCustomAttribute<DescriptionAttribute>()?.Description)
                            .Append(tool.GetCustomAttribute<DescriptionAttribute>()?.Description)
                            .Where(d => d != null);

            foreach (var text in texts)
                foreach (Match match in _quotedCron.Matches(text))
                    data.Add(tool.GetCustomAttribute<McpServerToolAttribute>()!.Name ?? tool.Name, match.Groups[1].Value);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Examples))]
    public void CronExample_ShouldBeAcceptedByTheApi(string tool, string example)
    {
        ZonedCron.TryParse(example, out _).Should().BeTrue(because: $"the description of {tool} shows '{example}'");
    }

    [Fact]
    public void CreateJob_ShouldShowACronExample()
    {
        Examples().Select(row => (string)row[0]).Should().Contain("create_job");
    }
}
