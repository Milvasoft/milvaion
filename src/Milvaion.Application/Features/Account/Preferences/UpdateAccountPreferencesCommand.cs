using Milvasoft.Components.CQRS.Command;
using System.Text.Json;

namespace Milvaion.Application.Features.Account.Preferences;

/// <summary>
/// Changes some panel preferences of the signed-in user and keeps the others.
/// </summary>
public record UpdateAccountPreferencesCommand : ICommand<Dictionary<string, JsonElement>>
{
    /// <summary>
    /// The preferences to change, by name. A null value removes the preference, so it falls back to the panel's default.
    /// </summary>
    public Dictionary<string, JsonElement> Changes { get; set; } = [];
}
