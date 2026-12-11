using FluentAssertions;
using Milvaion.Application.Features.Workflows.CreateWorkflow;
using Milvaion.Application.Workflows;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

/// <summary>
/// The example workflows under docs/examples/workflows stay valid create requests as the rules change.
/// </summary>
[Trait("Workflow Unit Tests", "Example workflows in the docs are valid.")]
public class ExampleWorkflowTests
{
    private static readonly JsonSerializerOptions _options = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static string Folder()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory != null && !Directory.Exists(Path.Combine(directory.FullName, "docs", "examples", "workflows")))
            directory = directory.Parent;

        return directory == null ? null : Path.Combine(directory.FullName, "docs", "examples", "workflows");
    }

    public static TheoryData<string> Examples()
    {
        var data = new TheoryData<string>();

        foreach (var file in Directory.GetFiles(Folder(), "*.json").Order())
            data.Add(Path.GetFileName(file));

        return data;
    }

    [Theory]
    [MemberData(nameof(Examples))]
    public void Example_ShouldBeAValidWorkflow(string file)
    {
        var command = JsonSerializer.Deserialize<CreateWorkflowCommand>(File.ReadAllText(Path.Combine(Folder(), file)), _options);

        command.Name.Should().NotBeNullOrWhiteSpace();
        command.IsActive.Should().BeFalse("an example must not start running on its own");
        WorkflowDefinitionRules.Validate(command.Steps, command.Edges).Should().BeEmpty();
    }

    private static System.Text.Json.Nodes.JsonObject TransformOf(string file, string key)
    {
        var command = JsonSerializer.Deserialize<CreateWorkflowCommand>(File.ReadAllText(Path.Combine(Folder(), file)), _options);

        return command.Steps.Single(s => s.Key == key).Config;
    }

    [Fact]
    public void PaymentReminders_ShouldListOnlyTheUnpaidInvoices()
    {
        var document = """{"steps":{"invoices":{"result":{"rows":[ {"customer":"Acme","amount":1500,"due":"2026-12-01","status":"Open"}, {"customer":"Beta","amount":200,"due":"2026-12-05","status":"Paid"}, {"customer":"Gamma","amount":75.5,"due":"2026-12-09","status":"Open"}]}}}}""";

        var result = JsonNode.Parse(WorkflowTransform.Run(TransformOf("sheets-to-whatsapp-payment-reminders.json", "unpaid"), document))!;

        result["count"]!.GetValue<int>().Should().Be(2);
        result["total"]!.GetValue<decimal>().Should().Be(1575.5m);
        result["text"]!.GetValue<string>().Should().Contain("Acme – 1500 TL").And.Contain("Gamma – 75.5 TL").And.NotContain("Beta");
    }

    [Fact]
    public void ExcelSummary_ShouldSumPerCity()
    {
        var document = """{"steps":{"orders":{"result":{"rows":[ {"id":"1","city":"Izmir","total":10},{"id":"2","city":"Konya","total":5},{"id":"3","city":"Izmir","total":2.5}]}}}}""";

        var result = JsonNode.Parse(WorkflowTransform.Run(TransformOf("excel-summary-by-gmail.json", "by_city"), document))!.AsArray();

        result.Should().HaveCount(2);
        var izmir = result.Single(r => r!["city"]!.GetValue<string>() == "Izmir")!;
        izmir["orders"]!.GetValue<int>().Should().Be(2);
        izmir["total"]!.GetValue<decimal>().Should().Be(12.5m);
    }

    [Fact]
    public void RateArchive_ShouldMakeOneRowPerCurrency()
    {
        var document = """{"steps":{"rates":{"result":{"amount":1,"base":"TRY","date":"2026-12-11","rates":{"EUR":0.025,"USD":0.0286}}}}}""";

        var result = JsonNode.Parse(WorkflowTransform.Run(TransformOf("api-to-excel-with-whatsapp-alert.json", "table"), document))!.AsArray();

        result.Should().HaveCount(2);
        result[0]!["currency"]!.GetValue<string>().Should().Be("EUR");
        result[0]!["tryPer"]!.GetValue<decimal>().Should().Be(40m);
        result[0]!["date"]!.GetValue<string>().Should().Be("2026-12-11");
    }
}
