using Milvasoft.Components.CQRS.Query;
using System.Text.Json;

namespace Milvaion.Application.Features.Account.Preferences;

/// <summary>
/// The panel preferences of the signed-in user.
/// </summary>
public record GetAccountPreferencesQuery : IQuery<Dictionary<string, JsonElement>>;
