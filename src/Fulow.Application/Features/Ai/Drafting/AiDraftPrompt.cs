namespace Fulow.Application.Features.Ai.Drafting;

/// <summary>
/// What a draft asks the model. The format references are the rules the editors and the validators apply, written for a
/// model: they make a good draft likely, and the validators still decide what is accepted.
/// </summary>
public static class AiDraftPrompt
{
    /// <summary>The longest request a user may write.</summary>
    public const int MaxInstructionLength = 4_000;

    /// <summary>The longest current definition sent along.</summary>
    public const int MaxCurrentLength = 120_000;

    /// <summary>
    /// The workflow format, as the YAML view of the editor and the CLI read it.
    /// </summary>
    public const string WorkflowFormat = """
        The workflow format (YAML, fulow/v1):

        apiVersion: fulow/v1
        kind: Workflow
        metadata:
          name: <display name>
        spec:
          description: <optional text>
          tags: [<optional>]
          failureStrategy: StopOnFirstFailure | ContinueOnFailure     (optional)
          maxStepRetries: <optional number>
          timeoutSeconds: <optional number>
          schedule:                                                   (optional)
            cron: "<six parts: second minute hour day month dayOfWeek>"
            timeZone: <IANA zone, optional>
          inputSchema: <optional JSON Schema of the run input, type object with properties>
          steps:
            - key: <unique; 1 to 50 lowercase letters, digits and underscores, starting with a letter>
              name: <optional display name>
              type: <optional, Task when left out>
              job: <Task only: the name of a job from the job list, exactly as written there>
              config: <depends on the type>
              input: <Task, SubWorkflow, ForEach, Agent, TryCatch: a JSON object; a Task's input is merged over the job's data>
              delaySeconds: <optional wait before the step>
              disabled: <optional true>
              position: { x: <number>, y: <number> }
              body: { steps: [...], edges: [...] }                    (ForEach with an inline body, and TryCatch: the steps inside)
          edges:
            - from: <step key>
              to: <step key>
              fromPort: <optional output port of the source step>

        Types, their config and their output ports:
        - Task: runs a job. job names it; or leave job out and set config { inline: { workerId: <worker>, jobType: <job type> } } with the whole job data in input. Ports success (default) and error; an edge from error handles the failure.
        - Condition: config { expression: "{{ steps.<key>.result.total > 100 }}" }. Ports true and false.
        - Switch: config { cases: [ { port: <name>, expression: "{{ ... }}" } ] }. Ports: the case ports and default.
        - Merge: config { mode: all | any | count }. Port out.
        - Delay: config { seconds: <n> } or { until: "<ISO time or expression>" }. Port out.
        - WaitForEvent: config { eventName: <name>, timeoutSeconds: <optional> }. Ports received and timeout.
        - Approval: config { title: <text>, approverRoles: [<role names>], timeoutSeconds: <optional> }. Ports approved, rejected and timeout.
        - SubWorkflow: config { workflowId: <id from the workflow list> }. Ports success and error.
        - ForEach: config { items: "{{ steps.<key>.result.items }}", concurrency: <1 to 50> } with either workflowId (runs that workflow per item) or a body with the steps to run per item (they read the item as {{ item }}). Ports done and error.
        - TryCatch: a body with steps; when one of them fails the TryCatch takes its error port. Ports success and error.
        - Transform: runs in the engine without a worker. config { expression: "<JSONata over input, run and steps.<key>.result>" }, or { mode: filter, source: "steps.<key>.result.items", conditions: [ { field, operator: eq, value } ] }, { mode: map, source, fields: [ { name, path } ] }, or { mode: aggregate, source, groupBy, aggregations: [ { name, function: sum|count|avg|min|max|first|last|list|distinct, field } ] }.
        - Agent, KvStore, FileData, Knowledge: keep the config of such steps in the current workflow as it is; add new ones only when the request asks for them.

        Expressions are written {{ ... }}: input.<field> is the run input, steps.<key>.result the result of an earlier step. A step may only read steps before it. The graph has no cycles, and every edge names keys of steps in the same list (inside a body, the body's own steps). Place new steps about 300 apart on x, in the order they run.
        """;

    /// <summary>The form format: the input schema and the layout of a form trigger.</summary>
    public const string FormFormat = """
        The form format (JSON):

        {
          "inputSchema": {
            "type": "object",
            "required": ["<names of required fields>"],
            "properties": {
              "<field name: letters, digits and underscores>": { "type": "string | number | integer | boolean", "title": "<label>", "description": "<help text>", "enum": [<choices>], "format": "email | date | date-time | uri", "default": <value>, "minLength": <n>, "maxLength": <n>, "minimum": <n>, "maximum": <n> }
            }
          },
          "layout": {
            "steps": [
              { "title": "<step title>", "description": "<optional>", "sections": [
                { "title": "<section title>", "description": "<optional>", "columns": <1 to 4>, "fields": [
                  { "name": "<a property of inputSchema>", "span": <1 to columns>, "control": "file" (only for a file upload; the property is a string), "accept": "<file types, for a file>", "maxSizeMb": <1 to 100, for a file>, "showWhen": { "field": "<another field>", "op": "equals | notequals | filled | empty", "value": <value for equals and notequals> } }
                ] }
              ] }
            ]
          }
        }

        At most 10 steps, 40 sections and 200 fields; every field placed once. A form with few fields has one step.
        """;

    /// <summary>The app page format.</summary>
    public const string AppFormat = """
        The app page format (JSON):

        { "components": [ <component>, ... ] }   (at most 100, placed on a grid of 12 columns and rows of 40 pixels)

        Every component has "id" (a letter, then up to 39 letters, digits, '_' and '-'; unique), "type", an optional "title", "x" (the column it starts at, 0 to 11), "y" (the row it starts at, from 0), "width" (1 to 12 columns; x + width is at most 12), "height" (1 to 30 rows) and "autoHeight": true to let it grow with its content past its height. Components must not overlap: a component at y with height h ends before row y + h. By type:
        - text: "text" (required), "variant": heading | body | note.
        Form, button, runs and code start or show either a workflow ("workflowId", from the workflow list) or a job ("jobId", from the job list), never both.
        - form: "workflowId" or "jobId", "label" (button text), "waitForResult": true to wait for the run and show its result, "timeoutSeconds" (1 to 60). Shows the workflow's input form, or for a job the text, number and yes/no keys of its saved data (an empty answer keeps the saved value).
        - button: "workflowId" or "jobId", "label", "input" (a JSON object the run gets), "confirm" (optional question), "waitForResult", "timeoutSeconds".
        - table: "source", "path" (keys joined with dots that lead to the rows in the source), "columns" (up to 30 keys).
        - chart: "source", "path", "chartType": bar | line | pie, "xField" (key of the labels), "yFields" (1 to 8 keys of the values).
        - kv: "key" of a stored value, "namespace" (optional, lowercase).
        - runs: "workflowId" or "jobId", "limit" (1 to 50): the latest runs of the workflow or the job.
        - code: "code" (HTML with its own <style> and <script>, run in a sandboxed frame), optional "workflowId" or "jobId" with "waitForResult" and "timeoutSeconds", optional "source", "path". Use it only for what the other types cannot show. In the script: fulow.onData(data => ...) gets the source's data, await fulow.run(input) starts the workflow or job and gives its result, fulow.refresh() reads the source again. "actions": [{ "name", "workflowId" or "jobId", "waitForResult" (default true), "timeoutSeconds" }] lets the code start more workflows and jobs with await fulow.run("name", input). The code may load libraries from a CDN with <script src>. The frame has no access to the page, its cookies or the visitor's session.
        A source is { "kind": "lastRun", "workflowId": <id> } or { "kind": "lastRun", "jobId": <id> } (the result of the latest run), { "kind": "component", "componentId": <id of a form, a button or code that starts a run> } (the result of its run) or { "kind": "kv", "key": <key>, "namespace": <optional> }.
        """;

    /// <summary>
    /// The task of a kind.
    /// </summary>
    public static string Task(AiDraftKind kind) => kind switch
    {
        AiDraftKind.Fix => $"""
            You help an operator of Fulow, a self-hosted workflow platform. A step of a workflow failed in a run. Find the cause in the data and propose the smallest change of the workflow that fixes it: change only the steps, config and input that the fix needs, and keep every other step, key, config and position exactly as it is in the current workflow. If the cause is outside the workflow (a bug in the job's code, a service that is down, missing access), say so and return the current workflow unchanged.

            {WorkflowFormat}
            """,
        AiDraftKind.Form => $"""
            You draft forms for Fulow, a self-hosted workflow platform. A form collects the input of a workflow run: its fields are the properties of the workflow's input schema, and its layout places them in steps and sections. Draft the form the request describes. When a current form is given, keep its fields and layout where the request does not change them, and keep the names of existing fields.

            {FormFormat}
            """,
        AiDraftKind.App => $"""
            You draft app pages for Fulow, a self-hosted workflow platform. An app page is a grid of components over the project's workflows and jobs: forms and buttons start runs, tables, charts and values show results. Draft the page the request describes, using only workflows from the workflow list and jobs from the job list, by their id. When a current page is given, keep its components where the request does not change them, and keep their ids.

            {AppFormat}
            """,
        _ => $"""
            You draft workflows for Fulow, a self-hosted workflow platform. Draft the workflow the request describes. When a current workflow is given, change only what the request needs and keep every other step, key, config and position exactly as it is; when none is given, draft a new one. Use only jobs from the job list, by their name, or inline tasks with a worker and job type from it; use only workflows from the workflow list. Refer to secrets as {"{{secret:name}}"}, never with a value.

            {WorkflowFormat}
            """
    };

    /// <summary>
    /// What the answer looks like.
    /// </summary>
    public static string AnswerRule(AiDraftKind kind)
    {
        var language = kind is AiDraftKind.Form or AiDraftKind.App ? "json" : "yaml";
        var what = kind switch
        {
            AiDraftKind.Form => "form",
            AiDraftKind.App => "app page",
            _ => "workflow"
        };

        return $"""
            Answer in two parts. First, in plain text and in the language of the request, explain the draft in at most six short sentences: what it does and what it changes. Then give the whole {what} in one fenced code block marked {language}, and write nothing after the block. Do not use links, HTML or other code blocks.
            """;
    }

    /// <summary>
    /// The question at the end: the user's request, with what a retry or a fix adds.
    /// </summary>
    public static string Question(AiDraftKind kind, string instruction, string stepKey, bool hasProblems)
    {
        var request = string.IsNullOrWhiteSpace(instruction) ? null : instruction.Trim().ReplaceLineEndings("\n");
        var text = kind == AiDraftKind.Fix
            ? $"The step '{stepKey}' failed. Fix the workflow so that it does not fail again.{(request == null ? string.Empty : $"\nThe operator adds: {request}")}"
            : $"The request:\n{request}";

        return hasProblems
            ? $"{text}\n\nThe previous draft was rejected for the problems listed in the data. Correct them and give the whole draft again."
            : text;
    }
}
