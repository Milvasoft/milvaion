namespace Milvasoft.Milvaion.Sdk.Domain.Enums;

/// <summary>
/// Represents the type of a workflow node.
/// </summary>
public enum WorkflowNodeType
{
    /// <summary>
    /// Standard task node that dispatches a scheduled job.
    /// </summary>
    Task,

    /// <summary>
    /// Decision node that evaluates an expression and routes flow through ports.
    /// </summary>
    Condition,

    /// <summary>
    /// Merge node that joins multiple branches.
    /// </summary>
    Merge,

    /// <summary>
    /// Decision node with any number of ports: the first case whose expression is true.
    /// </summary>
    Switch,

    /// <summary>
    /// Waits for a time or until a date.
    /// </summary>
    Delay,

    /// <summary>
    /// Waits for an event (<c>POST /workflows/events</c>) with its name and correlation, or until its timeout.
    /// </summary>
    WaitForEvent,

    /// <summary>
    /// Waits for people to approve or reject, in Milvaion or through links sent to notification channels, or until its timeout.
    /// </summary>
    Approval,

    /// <summary>
    /// Runs a workflow for every item of a list.
    /// </summary>
    ForEach,

    /// <summary>
    /// Runs another workflow and waits for it.
    /// </summary>
    SubWorkflow,

    /// <summary>
    /// An AI agent: a model that uses jobs, workflows and tools of MCP servers until it answers.
    /// </summary>
    Agent,

    /// <summary>
    /// Maps the outputs of earlier steps to a new output with a JSONata expression (or a Filter, Map or Aggregate made
    /// into one), inside the engine: no worker runs it. The value is fixed so that node types added beside it do not
    /// move it.
    /// </summary>
    Transform = 20,

    /// <summary>
    /// Reads, sets, increments or deletes a value of the project's key/value store, inside the engine: no worker runs it.
    /// The value is fixed so that node types added beside it do not move it.
    /// </summary>
    KvStore = 30,

    /// <summary>
    /// Reads a CSV, Excel or JSON file into rows, or writes rows to such a file, inside the engine.
    /// </summary>
    FileData = 40,

    /// <summary>
    /// Adds a document to a knowledge base, searches one by meaning, or removes a document, in the API: no worker runs it.
    /// </summary>
    Knowledge = 50,

    /// <summary>
    /// Runs a group of steps held inside the node (its body) and takes its <c>error</c> port, the catch branch, when one of
    /// them fails, instead of failing the run. The value is fixed so that node types added beside it do not move it.
    /// </summary>
    TryCatch = 60,
}
