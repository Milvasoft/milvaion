namespace Fulow.Application.Dtos.AiAssistantDtos;

/// <summary>
/// An element of the screen the user is on, as the guided tour read it.
/// </summary>
public record AssistantTourElementDto
{
    /// <summary>Id the tour gave it for this screen (e1, e2, ...).</summary>
    public string Id { get; set; }

    /// <summary>button, link, input, select, option, tab, ...</summary>
    public string Role { get; set; }

    /// <summary>What it says, cut and with personal data masked.</summary>
    public string Label { get; set; }

    /// <summary>Its data-tour name, when it has one.</summary>
    public string Tour { get; set; }
}

/// <summary>
/// A step of the tour that was shown, and what the user did with it.
/// </summary>
public record AssistantTourStepDto
{
    /// <summary>What it pointed at, as the label of the element; null for a step that only explained.</summary>
    public string Target { get; set; }

    /// <summary>What it said.</summary>
    public string Text { get; set; }

    /// <summary>done, skipped, timeout or offtrack (the user did something else).</summary>
    public string Outcome { get; set; }
}

/// <summary>
/// The screen the user is on, as Klavoz read it in the browser.
/// </summary>
public record AssistantTourScreenDto
{
    /// <summary>The path of the page.</summary>
    public string Route { get; set; }

    /// <summary>The page's title.</summary>
    public string Title { get; set; }

    /// <summary>A short summary of the page's state (an open dialog, a message on screen, what was done during the tour).</summary>
    public string State { get; set; }

    /// <summary>What the page says still stops the goal (for the builder: what stops saving, from its own check).</summary>
    public List<string> Unmet { get; set; } = [];

    /// <summary>The elements the step may point at.</summary>
    public List<AssistantTourElementDto> Elements { get; set; } = [];
}

/// <summary>
/// Asks for the next step of a guided tour, from the screen as it is now. The shape is Klavoz's protocol (<c>/v1/tour/next</c>).
/// </summary>
public record AssistantTourNextRequest
{
    /// <summary>Identifies the tour in the measurements.</summary>
    public Guid TourId { get; set; }

    /// <summary>The AI connection to use; the project's quick-step connection is used when there is one.</summary>
    public Guid Model { get; set; }

    /// <summary>What the user wants to learn to do, in their words.</summary>
    public string Goal { get; set; }

    /// <summary>How the screen was read: <c>tagged</c> (elements with data-tour first) or <c>untagged</c>.</summary>
    public string Mode { get; set; }

    /// <summary>The screen as it is now.</summary>
    public AssistantTourScreenDto Screen { get; set; } = new();

    /// <summary>The steps shown so far.</summary>
    public List<AssistantTourStepDto> Steps { get; set; } = [];

    /// <summary>How long reading the screen took in the browser, in milliseconds.</summary>
    public long ScreenMs { get; set; }
}

/// <summary>
/// The next step of a tour.
/// </summary>
public record AssistantTourNextDto
{
    /// <summary>Id of the element to point at, one of the request's; null for a step that only explains.</summary>
    public string Target { get; set; }

    /// <summary>What to say.</summary>
    public string Text { get; set; }

    /// <summary>click, input, route or none.</summary>
    public string WaitFor { get; set; }

    /// <summary>The goal is reached; the tour ends with this text.</summary>
    public bool Done { get; set; }

    /// <summary>What the step took.</summary>
    public AssistantTourMetricsDto Metrics { get; set; }
}

/// <summary>
/// What writing one step took.
/// </summary>
public record AssistantTourMetricsDto
{
    /// <summary>How long the model call took, in milliseconds.</summary>
    public long ModelMs { get; set; }

    /// <summary>Input tokens of the call.</summary>
    public long? InputTokens { get; set; }

    /// <summary>Output tokens of the call.</summary>
    public long? OutputTokens { get; set; }

    /// <summary>Cost of the call with the connection's prices, when they are known.</summary>
    public decimal? Cost { get; set; }

    /// <summary>The model that answered.</summary>
    public string Model { get; set; }

    /// <summary>The model pointed at an element that was not on the screen; the step is shown without a highlight.</summary>
    public bool InventedTarget { get; set; }
}

/// <summary>
/// How a tour ended.
/// </summary>
public record AssistantTourFinishRequest
{
    /// <summary>The tour.</summary>
    public Guid TourId { get; set; }

    /// <summary><c>tagged</c> or <c>untagged</c>.</summary>
    public string Mode { get; set; }

    /// <summary>done (the model said so), goal, closed, limit, restarted or error.</summary>
    public string Outcome { get; set; }

    /// <summary>Whether the page confirmed an action and the model took it for the goal.</summary>
    public bool GoalReached { get; set; }

    /// <summary>Steps shown.</summary>
    public int Steps { get; set; }
}

/// <summary>
/// What the tours of one mode measured since the server started.
/// </summary>
public record AssistantTourModeStatsDto
{
    /// <summary><c>tagged</c> or <c>untagged</c>.</summary>
    public string Mode { get; set; }

    /// <summary>Tours that asked for a first step.</summary>
    public int Started { get; set; }

    /// <summary>Tours that reported how they ended.</summary>
    public int Finished { get; set; }

    /// <summary>Tours that reached the target action.</summary>
    public int GoalReached { get; set; }

    /// <summary>GoalReached / Started.</summary>
    public double CompletionRate { get; set; }

    /// <summary>Steps produced.</summary>
    public int Steps { get; set; }

    /// <summary>Steps whose target the model invented (not on the screen); they were shown without a highlight.</summary>
    public int InvalidTargets { get; set; }

    /// <summary>Calls that failed or could not be read.</summary>
    public int Failures { get; set; }

    /// <summary>Average model call per step, in milliseconds.</summary>
    public double AverageModelMs { get; set; }

    /// <summary>Average screen reading per step in the browser, in milliseconds.</summary>
    public double AverageScreenMs { get; set; }

    /// <summary>Input tokens, all steps.</summary>
    public long InputTokens { get; set; }

    /// <summary>Output tokens, all steps.</summary>
    public long OutputTokens { get; set; }

    /// <summary>Cost, all steps whose cost is known.</summary>
    public decimal Cost { get; set; }
}
