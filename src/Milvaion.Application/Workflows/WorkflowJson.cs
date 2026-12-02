using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Milvaion.Application.Workflows;

/// <summary>
/// JSON settings of the database. Version 1 workflow definitions are upgraded when they are read.
/// </summary>
public static class WorkflowJson
{
    /// <summary>
    /// The options JSON columns are read and written with.
    /// </summary>
    public static JsonSerializerOptions StorageOptions { get; } = new()
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { UpgradeOnRead } }
    };

    private static void UpgradeOnRead(JsonTypeInfo typeInfo)
    {
        if (typeInfo.Type == typeof(WorkflowDefinition))
            typeInfo.OnDeserialized = static definition => WorkflowUpgrader.Upgrade((WorkflowDefinition)definition);
        else if (typeInfo.Type == typeof(WorkflowSnapshot))
            typeInfo.OnDeserialized = static snapshot => WorkflowUpgrader.Upgrade((WorkflowSnapshot)snapshot);
    }
}
