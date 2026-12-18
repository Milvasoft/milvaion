using Milvasoft.Fulow.Sdk.Domain.Enums;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fulow.Application.Workflows;

/// <summary>
/// A workflow to start from, shown in the template gallery.
/// </summary>
public sealed class WorkflowGalleryTemplate
{
    /// <summary>Fixed name of the template, also the key of its translated texts.</summary>
    public string Id { get; set; }

    /// <summary>Group it is listed under.</summary>
    public string Category { get; set; }

    /// <summary>Material icon.</summary>
    public string Icon { get; set; }

    /// <summary>What has to be set up first: a connector key, or <c>ai</c>, <c>smtp</c> or <c>sql</c>.</summary>
    public List<string> Needs { get; set; } = [];

    /// <summary>Request that creates the workflow, always paused.</summary>
    public JsonObject Workflow { get; set; }

    /// <summary>Trigger created with it (<c>kind</c>, <c>name</c>, <c>config</c>), or null.</summary>
    public JsonObject Trigger { get; set; }
}

/// <summary>
/// The templates that come with Fulow, one embedded JSON file each.
/// </summary>
public static class WorkflowTemplateGallery
{
    private static readonly Lazy<IReadOnlyList<WorkflowGalleryTemplate>> _all = new(Load);

    /// <summary>Every template, by category and id.</summary>
    public static IReadOnlyList<WorkflowGalleryTemplate> All => _all.Value;

    private static List<WorkflowGalleryTemplate> Load()
    {
        var assembly = typeof(WorkflowTemplateGallery).Assembly;

        return [.. assembly.GetManifestResourceNames().Where(n => n.StartsWith("Fulow.Templates.", StringComparison.Ordinal)).Select(Read)
                           .OrderBy(t => t.Category, StringComparer.Ordinal).ThenBy(t => t.Id, StringComparer.Ordinal)];

        WorkflowGalleryTemplate Read(string resource)
        {
            using var stream = assembly.GetManifestResourceStream(resource);

            var template = JsonSerializer.Deserialize<WorkflowGalleryTemplate>(stream, JsonSerializerOptions.Web);

            // The files name the node types for whoever reads them. The API takes and returns them as numbers.
            foreach (var step in template.Workflow["steps"]!.AsArray())
                step!["nodeType"] = (int)Enum.Parse<WorkflowNodeType>(step["nodeType"]!.GetValue<string>());

            return template;
        }
    }
}
