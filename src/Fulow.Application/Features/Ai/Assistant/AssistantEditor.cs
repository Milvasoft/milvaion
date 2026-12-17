using Fulow.Application.Dtos.AiAssistantDtos;
using Fulow.Application.Features.Ai.Drafting;
using Fulow.Application.Interfaces.Ai;
using System.Text.Json;

namespace Fulow.Application.Features.Ai.Assistant;

/// <summary>
/// An editor attached to the assistant: the workflow builder, a failed step being fixed, the form designer or the app
/// designer. The assistant reads what the editor holds and proposes a change with <see cref="ProposeDraft"/>; the editor
/// shows it as its changes, checks it as a save does, and the user accepts or discards it. Nothing is saved by the
/// assistant.
/// </summary>
public static class AssistantEditor
{
    /// <summary>Name of the tool that sends a draft to the attached editor.</summary>
    public const string ProposeDraft = "propose_draft";

    /// <summary>The editors that can be attached.</summary>
    public static IReadOnlyList<string> Kinds { get; } = ["workflow", "fix", "form", "app"];

    /// <summary>The kind of an attached editor, or null when there is none or it is not one of <see cref="Kinds"/>.</summary>
    public static string Kind(string kind) => Kinds.FirstOrDefault(k => string.Equals(k, kind?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The draft kind an editor takes: a fix is a workflow.</summary>
    public static AiDraftKind DraftKind(string kind) => kind switch
    {
        "form" => AiDraftKind.Form,
        "app" => AiDraftKind.App,
        _ => AiDraftKind.Workflow
    };

    /// <summary>What a draft of the kind is called in the tool's arguments.</summary>
    public static string DraftName(string kind) => kind == "fix" ? "workflow" : kind;

    /// <summary>The tool. It changes nothing on the server: the editor shows the draft and the user decides.</summary>
    public static AssistantTool ProposeDraftTool { get; } = new(ProposeDraft,
        "Sends a draft to the editor the user has open and attached to this conversation (the <editor> block of their message says which). "
        + "The editor shows it as its changes and checks it as a save would; the user accepts or discards it, and nothing is saved until they save the editor. "
        + "Give the whole definition, not a part: for a workflow the fulow/v1 YAML, for a form or an app page the JSON, in the format the <editor> block gives. "
        + "Only call it when an editor is attached; to change something that is not open in an editor, use the other tools.",
        """{"type":"object","properties":{"kind":{"type":"string","enum":["workflow","form","app"]},"content":{"type":"string","description":"The whole definition."},"explanation":{"type":"string","description":"What the draft does and changes, in at most six short sentences, in the user's language."}},"required":["kind","content","explanation"]}""",
        true);

    /// <summary>The longest content of an editor sent along.</summary>
    public const int MaxContentLength = AiDraftPrompt.MaxCurrentLength;

    /// <summary>Why the editor cannot be sent along, or null when it can.</summary>
    public static string Problem(AssistantEditorRequest editor)
        => editor?.Content?.Length > MaxContentLength ? $"What the editor holds is longer than {MaxContentLength:N0} characters." : null;

    /// <summary>
    /// The block the model gets after the user's message: which editor is open, what it holds, the format and how to
    /// propose a change. Null when the editor is not one of <see cref="Kinds"/>.
    /// </summary>
    public static string Block(AssistantEditorRequest editor)
    {
        var kind = Kind(editor?.Kind);

        if (kind == null)
            return null;

        var content = editor.Content?.ReplaceLineEndings("\n");

        var what = kind switch
        {
            "form" => "the form designer of a workflow (its input form: the input schema and the layout)",
            "app" => "the app designer (the components of an app page)",
            "fix" => "the workflow builder, to fix a step that failed in a run",
            _ => "the workflow builder"
        };

        var format = kind switch
        {
            "form" => AiDraftPrompt.FormFormat,
            "app" => AiDraftPrompt.AppFormat,
            _ => AiDraftPrompt.WorkflowFormat
        };

        var fix = kind == "fix" && editor.OccurrenceId is { } occurrenceId
            ? $"\nThe step '{Clean(editor.StepKey)}' failed in the run with occurrence id {occurrenceId}: read it with get_occurrence, find the cause and propose the smallest change of the workflow that fixes it. If the cause is outside the workflow (a bug in the job's code, a service that is down, missing access), say so and propose nothing."
            : string.Empty;

        var language = kind is "form" or "app" ? "json" : "yaml";
        var current = string.IsNullOrWhiteSpace(content) ? "The editor is empty: a draft starts from nothing." : $"What the editor holds now:\n```{language}\n{content}\n```";

        return $"""
            <editor kind="{kind}">
            The user sent this from {what}, which is attached to the conversation. To change what it holds, call {ProposeDraft} with kind "{DraftName(kind)}" and the whole new definition: the editor shows it as its changes for the user to accept or discard. Do not change it with other tools, and keep everything the request does not change exactly as it is. Use only jobs and workflows that exist (list_jobs, list_workflows); refer to secrets as {"{{secret:name}}"}, never with a value.{fix}

            {format}

            {current}
            </editor>
            """;
    }

    /// <summary>The draft of a <see cref="ProposeDraft"/> call, checked as the editors check a draft, or the reason it cannot be shown.</summary>
    public static (string Kind, AiDraftOutput Draft, string Error) Read(string arguments, string attached)
    {
        if (Kind(attached) is not { } editor)
            return (null, null, "No editor is attached to this conversation, so there is nowhere to show a draft. Change it with the other tools, or ask the user to open the editor and use its AI button.");

        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments);
            var root = document.RootElement;

            string Text(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

            var kind = Text("kind")?.Trim();

            if (kind != DraftName(editor))
                return (null, null, $"The attached editor takes a {DraftName(editor)}; give kind \"{DraftName(editor)}\".");

            var content = Text("content");

            if (string.IsNullOrWhiteSpace(content))
                return (null, null, "content is the whole definition.");

            if (content.Length > MaxContentLength)
                return (null, null, $"The draft is longer than {MaxContentLength:N0} characters.");

            var language = kind == "workflow" ? "yaml" : "json";
            var draft = AiDraftOutput.Parse($"{Text("explanation")}\n```{language}\n{content.Trim('\n')}\n```", DraftKind(editor));

            return draft.Errors.Count > 0
                ? (null, null, $"The draft was not shown, it has problems. Correct them and call {ProposeDraft} again with the whole definition:\n- {string.Join("\n- ", draft.Errors)}")
                : (editor, draft, null);
        }
        catch (JsonException)
        {
            return (null, null, "The arguments are not JSON.");
        }
    }

    private static string Clean(string text) => new([.. (text ?? string.Empty).Take(50).Where(c => char.IsLetterOrDigit(c) || c == '_')]);
}
