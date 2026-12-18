using FluentAssertions;
using Fulow.Application.Importing;
using Fulow.Application.Workflows;
using Milvasoft.Fulow.Sdk.Domain.Enums;
using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Fulow.UnitTests.ImportTests;

/// <summary>
/// n8n's Edit Fields, Code and Stop and Error nodes: the expressions and scripts they become give what n8n gave.
/// </summary>
[Trait("Application Unit Tests", "n8n data nodes become Transform steps and scripts.")]
public class N8nDataNodeTests
{
    private const string _order = """{ "id": 7, "name": "Ada", "address": { "city": "Konya" }, "Order Id": "A-1" }""";

    [Theory]
    // 3.4: typed fields, dots make nested objects, text around a reference.
    [InlineData(3.4, """{ "assignments": { "assignments": [ { "name": "customer.name", "value": "={{ $json.name }}", "type": "string" }, { "name": "customer.city", "value": "={{ $json.address.city }}", "type": "string" }, { "name": "count", "value": "3", "type": "number" }, { "name": "hello", "value": "=Hi {{ $json.name }}!", "type": "string" } ] } }""",
                """{ "customer": { "name": "Ada", "city": "Konya" }, "count": 3, "hello": "Hi Ada!" }""")]
    // Keeping the other fields of the input.
    [InlineData(3.4, """{ "includeOtherFields": true, "assignments": { "assignments": [ { "name": "name", "value": "Grace", "type": "string" } ] } }""",
                """{ "id": 7, "name": "Grace", "address": { "city": "Konya" }, "Order Id": "A-1" }""")]
    // A property name with a space.
    [InlineData(3.4, """{ "assignments": { "assignments": [ { "name": "order", "value": "={{ $json[\"Order Id\"] }}", "type": "string" } ] } }""", """{ "order": "A-1" }""")]
    // 3.0 to 3.2.
    [InlineData(3.2, """{ "include": "none", "fields": { "values": [ { "name": "ok", "type": "booleanValue", "booleanValue": "true" }, { "name": "id", "type": "numberValue", "numberValue": "={{ $json.id }}" } ] } }""", """{ "ok": true, "id": 7 }""")]
    // 2: a list per type, the input is dropped only when asked.
    [InlineData(2, """{ "keepOnlySet": true, "values": { "string": [ { "name": "a", "value": "x" } ], "number": [ { "name": "b", "value": 2 } ] } }""", """{ "a": "x", "b": 2 }""")]
    // Raw JSON.
    [InlineData(3.4, """{ "mode": "raw", "jsonOutput": "{ \"a\": [1, 2] }" }""", """{ "a": [1, 2] }""")]
    public void EditFields_BecomesATransform(double version, string parameters, string expected)
    {
        var step = Step("n8n-nodes-base.set", version, parameters);

        step.NodeType.Should().Be(WorkflowNodeType.Transform);
        step.Status.Should().Be(ImportItemStatus.Converted, string.Join(" ", step.Notes.Select(n => n.Message)));

        var result = Evaluate(step.Config, JsonNode.Parse(_order));

        JsonNode.DeepEquals(result, JsonNode.Parse(expected)).Should().BeTrue($"the step gave {result?.ToJsonString()}");
    }

    [Fact]
    public void EditFields_WithJavaScript_IsConvertedAndFlagged()
    {
        var step = Step("n8n-nodes-base.set", 3.4, """{ "assignments": { "assignments": [ { "name": "up", "value": "={{ $json.name.toUpperCase() }}", "type": "string" }, { "name": "id", "value": "={{ $json.id }}", "type": "number" } ] } }""");

        step.NodeType.Should().Be(WorkflowNodeType.Transform);
        step.Status.Should().Be(ImportItemStatus.NeedsAttention);
        Evaluate(step.Config, JsonNode.Parse(_order))["id"].GetValue<double>().Should().Be(7);
    }

    [Fact]
    public void StopAndError_FailsTheRunWithItsMessage()
    {
        var step = Step("n8n-nodes-base.stopAndError", 1, """{ "errorMessage": "No \"stock\" left" }""");

        var run = () => Evaluate(step.Config, JsonNode.Parse(_order));

        run.Should().Throw<Exception>().WithMessage("*No \"stock\" left*");
    }

    [Theory]
    [InlineData("""{ "jsCode": "return items.map(i => ({ json: { total: i.json.id * 2 } }));" }""", """{ "total": 14 }""")]
    [InlineData("""{ "jsCode": "const a = $input.first().json;\nreturn [{ json: { a: a.name } }, { json: { a: $json.id } }];" }""", """[ { "a": "Ada" }, { "a": 7 } ]""")]
    [InlineData("""{ "mode": "runOnceForEachItem", "jsCode": "return { json: { ...$json, seen: true, address: undefined } };" }""", """{ "id": 7, "name": "Ada", "Order Id": "A-1", "seen": true }""")]
    [InlineData("""{ "jsCode": "return { n: $('Fetch').first().json.name };" }""", """{ "n": "Ada" }""")]
    [InlineData("""{ "language": "python", "pythonCode": "total = 0\nfor i in _input.all():\n    total += i['json']['id']\nreturn [{'json': {'total': total}}]" }""", """{ "total": 7 }""")]
    public async Task Code_BecomesAScriptThatGivesTheSameItems(string parameters, string expected)
    {
        var (step, data) = Script(parameters);

        step.Status.Should().Be(ImportItemStatus.Converted, string.Join(" ", step.Notes.Select(n => n.Message)));

        var output = await RunAsync(data);

        JsonNode.DeepEquals(output, JsonNode.Parse(expected)).Should().BeTrue($"the script gave {output?.ToJsonString()}");
    }

    [Fact]
    public void Code_WithHelpersOfN8n_IsFlagged()
    {
        var (step, _) = Script("""{ "jsCode": "const r = await this.helpers.httpRequest({ url: 'https://a.example.com' });\nreturn [{ json: r }];" }""");

        step.Status.Should().Be(ImportItemStatus.NeedsAttention);
        step.Notes.Should().Contain(n => n.Message.Contains("this.helpers"));
    }

    [Fact]
    public void Code_WithDoubleBraces_IsAPlaceholder()
        => Step("n8n-nodes-base.code", 2, """{ "jsCode": "return [{ json: { t: '{{ x }}' } }];" }""").NodeType.Should().Be(WorkflowNodeType.Delay);

    [Fact]
    public void StepsAfterCode_ReadItsOutput()
    {
        var workflow = Workflow("n8n-nodes-base.code", 2, """{ "jsCode": "return items;" }""",
                                """, { "id": "4", "name": "Next", "type": "n8n-nodes-base.set", "typeVersion": 3.4, "position": [600,0], "parameters": { "assignments": { "assignments": [ { "name": "x", "value": "={{ $json.total }}", "type": "string" } ] } } }""",
                                """, "Node": { "main": [[{ "node": "Next", "type": "main", "index": 0 }]] }""");

        workflow.Steps.Single(s => s.Key == "next").Config["expression"].GetValue<string>().Should().Contain("steps.node.result.outputs.data.total");
    }

    private static ImportStepSpec Step(string type, double version, string parameters) => Workflow(type, version, parameters).Steps.Single(s => s.Key == "node");

    private static (ImportStepSpec Step, JsonObject Data) Script(string parameters)
    {
        var workflow = Workflow("n8n-nodes-base.code", 2, parameters);
        var step = workflow.Steps.Single(s => s.Key == "node");
        var data = (JsonObject)workflow.Jobs.Single(j => j.Ref == step.JobRef).JobData.DeepClone();

        workflow.Jobs.Single(j => j.Ref == step.JobRef).JobName.Should().Be("ScriptJob");

        // The values with expressions are the step's input, merged over the job's data.
        foreach (var (key, value) in step.Input as JsonObject ?? [])
            data[key] = value.DeepClone();

        return (step, data);
    }

    private static ImportWorkflowSpec Workflow(string type, double version, string parameters, string moreNodes = "", string moreLinks = "")
    {
        var environment = new ImportEnvironment
        {
            Workers = [new ImportWorkerInfo("script-worker-01", true, ["ScriptJob"]), new ImportWorkerInfo("http-worker-01", true, ["HttpRequestSenderJob"])]
        };

        var plan = ImportPlanner.Plan(ImportSource.N8n, [new ImportFile { Name = "w.json", Content = $$"""
            { "id": "w", "name": "W", "nodes": [
                { "id": "1", "name": "Start", "type": "n8n-nodes-base.manualTrigger", "typeVersion": 1, "position": [0,0], "parameters": {} },
                { "id": "2", "name": "Fetch", "type": "n8n-nodes-base.httpRequest", "typeVersion": 4.2, "position": [200,0], "parameters": { "url": "https://a.example.com" } },
                { "id": "3", "name": "Node", "type": "{{type}}", "typeVersion": {{version.ToString(System.Globalization.CultureInfo.InvariantCulture)}}, "position": [400,0], "parameters": {{parameters}} }{{moreNodes}}
              ],
              "connections": {
                "Start": { "main": [[{ "node": "Fetch", "type": "main", "index": 0 }]] },
                "Fetch": { "main": [[{ "node": "Node", "type": "main", "index": 0 }]] }{{moreLinks}}
              } }
            """ }], new ImportOptions(), environment);

        return plan.Items.Single(i => i.Workflow != null).Workflow;
    }

    private static JsonNode Evaluate(JsonObject config, JsonNode fetched)
        => JsonNode.Parse(WorkflowTransform.Run(config, new JsonObject { ["input"] = new JsonObject(), ["steps"] = new JsonObject { ["fetch"] = new JsonObject { ["result"] = fetched } } }.ToJsonString()) ?? "null");

    private static async Task<JsonNode> RunAsync(JsonObject data)
    {
        var python = data["language"].GetValue<string>() == "Python";
        var folder = Directory.CreateTempSubdirectory("fulow-n8n-");

        try
        {
            var main = Path.Combine(folder.FullName, python ? "main.py" : "main.js");
            var outputs = Path.Combine(folder.FullName, "outputs.json");
            var input = data["inputFiles"]["n8n-input.json"].GetValue<string>().Replace("{{ toJson(steps.fetch.result) }}", _order);

            input.Should().NotContain("{{");
            await File.WriteAllTextAsync(main, data["code"].GetValue<string>());
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "n8n-input.json"), input);

            var start = new ProcessStartInfo(python ? OperatingSystem.IsWindows() ? "python" : "python3" : "node", [main]) { WorkingDirectory = folder.FullName, RedirectStandardError = true };
            start.Environment["FULOW_OUTPUTS_FILE"] = outputs;

            using var process = Process.Start(start);
            var error = await process.StandardError.ReadToEndAsync();

            await process.WaitForExitAsync();
            process.ExitCode.Should().Be(0, error);

            return JsonNode.Parse(await File.ReadAllTextAsync(outputs))["data"];
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
