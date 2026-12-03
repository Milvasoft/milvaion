using Microsoft.Extensions.Options;
using Milvaion.Application.Utils.Models.Options;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Features.Workflows.Agents;

/// <summary>
/// The MCP servers Agent steps may call (<c>MilvaionConfig:Agents:AllowedMcpServers</c>), for the step's settings.
/// </summary>
public record GetAllowedMcpServersQuery : IQuery<List<string>>;

/// <summary>
/// Handles <see cref="GetAllowedMcpServersQuery"/>.
/// </summary>
public class GetAllowedMcpServersQueryHandler(IOptions<AgentOptions> options) : IInterceptable, IQueryHandler<GetAllowedMcpServersQuery, List<string>>
{
    /// <inheritdoc/>
    public Task<Response<List<string>>> Handle(GetAllowedMcpServersQuery request, CancellationToken cancellationToken)
        => Task.FromResult(Response<List<string>>.Success(Addresses(options.Value.AllowedMcpServers)));

    /// <summary>
    /// The addresses of the allowed servers as a step names them. An entry with a user name, a query or a fragment is left
    /// out: those parts may carry a key. A step can still name such a server by typing it.
    /// </summary>
    public static List<string> Addresses(IEnumerable<string> allowed)
        => [.. (allowed ?? [])
               .Select(entry => Uri.TryCreate(entry?.Trim(), UriKind.Absolute, out var uri) ? uri : null)
               .Where(uri => uri != null
                             && uri.Scheme is "http" or "https"
                             && uri.UserInfo.Length == 0
                             && uri.Query.Length == 0
                             && uri.Fragment.Length == 0)
               .Select(uri => uri.AbsoluteUri)
               .Distinct(StringComparer.Ordinal)
               .Order(StringComparer.Ordinal)];
}
