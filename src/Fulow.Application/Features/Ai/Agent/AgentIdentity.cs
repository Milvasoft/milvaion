using Fulow.Application.Utils.PermissionManager;
using System.Reflection;
using System.Security.Claims;

namespace Fulow.Application.Features.Ai.Agent;

/// <summary>
/// Who the background agent is while it works: a service identity that may only read. Tools check their permissions
/// against it the same way they check a user's; whatever would change something, the agent can only propose.
/// </summary>
public static class AgentIdentity
{
    /// <summary>The name in logs and audit records.</summary>
    public const string Name = "Fulow Agent";

    private static readonly AsyncLocal<ClaimsPrincipal> _current = new();

    /// <summary>The agent, while code runs on its behalf; otherwise null.</summary>
    public static ClaimsPrincipal Current => _current.Value;

    /// <summary>The permissions of the agent: every list and detail permission, nothing that changes data.</summary>
    public static IReadOnlyList<string> Permissions { get; } =
        [.. typeof(PermissionCatalog).GetNestedTypes(BindingFlags.Public | BindingFlags.Static)
                                     .Where(t => t.Name != "App")
                                     .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.Static))
                                     .Where(f => f.IsLiteral && f.FieldType == typeof(string))
                                     .Select(f => (string)f.GetRawConstantValue())
                                     .Where(p => p.EndsWith(".List", StringComparison.Ordinal) || p.EndsWith(".Detail", StringComparison.Ordinal))
                                     .Distinct(StringComparer.Ordinal)
                                     .Order(StringComparer.Ordinal)];

    /// <summary>Runs what follows as the agent, until the result is disposed.</summary>
    public static IDisposable Enter()
    {
        var previous = _current.Value;
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, Name), .. Permissions.Select(p => new Claim(ClaimTypes.Role, p))], "FulowAgent", ClaimTypes.Name, ClaimTypes.Role);

        _current.Value = new ClaimsPrincipal(identity);

        return new Scope(previous);
    }

    private sealed class Scope(ClaimsPrincipal previous) : IDisposable
    {
        public void Dispose() => _current.Value = previous;
    }
}
