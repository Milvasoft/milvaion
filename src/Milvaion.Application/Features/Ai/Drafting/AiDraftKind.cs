namespace Milvaion.Application.Features.Ai.Drafting;

/// <summary>
/// What an AI draft is of.
/// </summary>
public enum AiDraftKind
{
    /// <summary>A workflow in the milvaion/v1 YAML format, new or a change of the one being edited.</summary>
    Workflow = 0,

    /// <summary>A change of the workflow being edited that fixes a failed step of one of its runs.</summary>
    Fix = 1,

    /// <summary>A form: the input schema of the workflow and the layout of its form trigger.</summary>
    Form = 2,

    /// <summary>The components of an app page.</summary>
    App = 3
}
