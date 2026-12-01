using AiWorker.Jobs;
using AiWorker.Options;
using AiWorker.Services;
using FluentAssertions;
using Milvasoft.Milvaion.Sdk.Worker.Utils;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.WorkerTests;

[Trait("Worker Unit Tests", "AiWorker prompt templating, JSON answers and provider selection.")]
public class AiWorkerTests
{
    [Fact]
    public void Render_ShouldFillPlaceholdersCaseInsensitively()
    {
        var variables = new Dictionary<string, object> { ["Name"] = "Milvaion", ["count"] = 3 };

        AiPromptHelper.Render("Hello {{name}}, you have {{ count }} jobs.", variables).Should().Be("Hello Milvaion, you have 3 jobs.");
    }

    [Fact]
    public void Render_ShouldLeaveUnknownPlaceholdersVisible()
    {
        var variables = new Dictionary<string, object> { ["known"] = "x" };

        AiPromptHelper.Render("{{known}} {{unknown}}", variables).Should().Be("x {{unknown}}");
    }

    [Fact]
    public void Render_ShouldInsertJsonValuesFromDeserializedJobData()
    {
        // Job data arrives as JSON, so Variables values are JsonElements.
        var variables = JsonSerializer.Deserialize<Dictionary<string, object>>("""{"title":"Report","rows":[1,2],"meta":{"a":true}}""");

        AiPromptHelper.Render("{{title}}|{{rows}}|{{meta}}", variables).Should().Be("""Report|[1,2]|{"a":true}""");
    }

    [Fact]
    public void Render_WithoutVariables_ShouldReturnTemplate()
    {
        AiPromptHelper.Render("{{x}}", null).Should().Be("{{x}}");
    }

    [Theory]
    [InlineData("""{"ok":true}""")]
    [InlineData("```json\n{\"ok\":true}\n```")]
    [InlineData("```\n{\"ok\":true}\n```")]
    [InlineData("Here you go:\n{\"ok\":true}\nThanks.")]
    public void ParseJsonAnswer_ShouldFindTheObject(string text)
    {
        var node = AiPromptHelper.ParseJsonAnswer(text);

        node.Should().BeOfType<JsonObject>();
        node!["ok"]!.GetValue<bool>().Should().BeTrue();
    }

    [Fact]
    public void ParseJsonAnswer_ShouldAcceptArrays()
    {
        AiPromptHelper.ParseJsonAnswer("[1,2,3]").Should().BeOfType<JsonArray>();
    }

    [Theory]
    [InlineData("")]
    [InlineData("no json here")]
    [InlineData("{\"cut\": \"off")]
    [InlineData("42")]
    public void ParseJsonAnswer_ShouldReturnNullForNonJson(string text)
    {
        AiPromptHelper.ParseJsonAnswer(text).Should().BeNull();
    }

    [Theory]
    [InlineData(429, true)]
    [InlineData(500, true)]
    [InlineData(529, true)]
    [InlineData(408, true)]
    [InlineData(400, false)]
    [InlineData(401, false)]
    [InlineData(404, false)]
    public void IsTransientStatus_ShouldRetryOnlyRecoverableErrors(int status, bool expected)
    {
        AiPromptHelper.IsTransientStatus(status).Should().Be(expected);
    }

    [Fact]
    public void Resolve_ShouldUseNamedThenDefaultConfiguration()
    {
        var options = new AiWorkerOptions
        {
            DefaultConfigName = "Claude",
            Providers = new()
            {
                ["Claude"] = new AiProviderConfig { Type = AiProviderType.Anthropic },
                ["OpenAI"] = new AiProviderConfig { Type = AiProviderType.OpenAI }
            }
        };

        options.Resolve("openai", out var named).Type.Should().Be(AiProviderType.OpenAI);
        named.Should().Be("OpenAI");

        options.Resolve(null, out var fallback).Type.Should().Be(AiProviderType.Anthropic);
        fallback.Should().Be("Claude");

        options.Resolve("Missing", out var missing).Should().BeNull();
        missing.Should().BeNull();
    }

    [Fact]
    public void Resolve_WithSingleConfigurationAndNoDefault_ShouldUseIt()
    {
        var options = new AiWorkerOptions { Providers = new() { ["Gemini"] = new AiProviderConfig { Type = AiProviderType.Gemini } } };

        options.Resolve("", out var name).Type.Should().Be(AiProviderType.Gemini);
        name.Should().Be("Gemini");
    }

    [Fact]
    public void Result_ShouldSerializeParsedJsonAndHaveASchemaForMappings()
    {
        var result = new AiJobResult { Text = "{\"title\":\"Hi\"}", Json = AiPromptHelper.ParseJsonAnswer("{\"title\":\"Hi\"}") };

        // The SDK serializes typed results with default options; data mapping paths are case-insensitive.
        var json = JsonNode.Parse(JsonSerializer.Serialize(result));

        json!["Json"]!["title"]!.GetValue<string>().Should().Be("Hi");

        var schema = JobDataTypeHelper.GenerateSchemaJson(typeof(AiJobResult));

        schema.Should().Contain("\"text\"").And.Contain("\"json\"");
    }

    [Fact]
    public void Resolve_WithoutConfigName_ShouldPickTheConfigurationThatListsTheModel()
    {
        var options = new AiWorkerOptions
        {
            DefaultConfigName = "Claude",
            Providers = new()
            {
                ["Claude"] = new AiProviderConfig { Type = AiProviderType.Anthropic, DefaultModel = "claude-opus-5-5", Models = ["claude-haiku-5-5"] },
                ["OpenAI"] = new AiProviderConfig { Type = AiProviderType.OpenAI, DefaultModel = "gpt-5", Models = ["gpt-5-mini"] }
            }
        };

        options.Resolve(null, out var byModel, "GPT-5-MINI").Type.Should().Be(AiProviderType.OpenAI);
        byModel.Should().Be("OpenAI");

        options.Resolve(null, out var unknownModel, "some-other-model");
        unknownModel.Should().Be("Claude");

        options.Resolve("Claude", out var explicitName, "gpt-5");
        explicitName.Should().Be("Claude");

        options.GetModelChoices().Should().Equal("claude-opus-5-5", "claude-haiku-5-5", "gpt-5", "gpt-5-mini");
    }

    [Theory]
    [InlineData("\"Json\"")]
    [InlineData("\"json\"")]
    [InlineData("1")]
    public void JobData_ShouldAcceptResponseFormatAsNameOrNumber(string format)
    {
        // Workers deserialize job data with these options (JobContext.GetData); the dashboard drop-down writes the name.
        var data = JsonSerializer.Deserialize<AiJobData>($$"""{"prompt":"x","responseFormat":{{format}}}""", Milvasoft.Milvaion.Sdk.Worker.Options.ConstantJsonOptions.PropNameCaseInsensitive);

        data!.ResponseFormat.Should().Be(AiResponseFormat.Json);
    }

    [Fact]
    public void JobDataSchema_ShouldStillListTheFormatNames()
        => JobDataTypeHelper.GenerateSchemaJson(typeof(AiJobData)).Should().Contain("\"Text\"").And.Contain("\"Json\"");
}
