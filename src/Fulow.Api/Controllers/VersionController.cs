using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Fulow.Application.Utils;
using System.Net;

namespace Fulow.Api.Controllers;

/// <summary>
/// The version of the running API, for deploy checks and monitoring.
/// </summary>
/// <remarks>
/// Anonymous, like the health checks: it reports the release only, the same text the image tag carries.
/// </remarks>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[AllowAnonymous]
public class VersionController : ControllerBase
{
    /// <summary>
    /// Gets the version of the running API, for example <c>{"version":"2.5.2"}</c>.
    /// </summary>
    [HttpGet]
    [ProducesResponseType<VersionResponse>((int)HttpStatusCode.OK)]
    public IActionResult GetVersion() => Ok(new VersionResponse(FulowVersion.Current));

    /// <summary>
    /// The version of the running API.
    /// </summary>
    /// <param name="Version">The release, as written in <c>src/Fulow.Api/VERSION</c>.</param>
    public sealed record VersionResponse(string Version);
}
