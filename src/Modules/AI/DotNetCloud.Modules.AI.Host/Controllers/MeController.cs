using DotNetCloud.Core.Grpc;
using DotNetCloud.Modules.Sdk.Api;
using Microsoft.AspNetCore.Mvc;

namespace DotNetCloud.Modules.AI.Host.Controllers;

/// <summary>
/// REST API controller for the acting user's identity inside the module UI.
/// </summary>
/// <remarks>
/// A sandboxed module frame has no cookie and no identity of its own: the core proxy attaches a
/// short-lived assertion per request. The UI still needs to know who it is acting as, so this endpoint
/// reports the asserting user. Only the id is available — this module declares no
/// <c>IUserDirectory</c> capability, so it cannot resolve a display name. The administrator flag
/// comes from the core's current-user lookup and gates the admin-mode toggle in the UI; every admin
/// tool call and confirmation re-checks it server-side.
/// </remarks>
[Route("api")]
public class MeController : ControllerBase
{
    private readonly IModuleUserAssertionAccessor _userAssertion;
    private readonly IDncModuleApi _moduleApi;

    /// <summary>Initializes a new instance of the <see cref="MeController"/> class.</summary>
    /// <param name="userAssertion">The verified assertion of the proxied request.</param>
    /// <param name="moduleApi">The core module API client (role lookup).</param>
    public MeController(IModuleUserAssertionAccessor userAssertion, IDncModuleApi moduleApi)
    {
        _userAssertion = userAssertion;
        _moduleApi = moduleApi;
    }

    /// <summary>Returns the acting user's id and whether they are an administrator.</summary>
    /// <returns>The caller's identity.</returns>
    [HttpGet("v1/me")]
    public async Task<IActionResult> GetMe()
    {
        var userId = _userAssertion.GetCurrentUserId();
        if (userId is not { } value || value == Guid.Empty)
        {
            return Unauthorized();
        }

        var isAdministrator = false;
        try
        {
            var current = await _moduleApi.GetCurrentUserAsync(HttpContext.RequestAborted);
            isAdministrator = current.Roles.Any(role =>
                string.Equals(role, "Administrator", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A role lookup hiccup must not break the page: the flag falls back to false and every
            // admin operation is still refused server-side.
            isAdministrator = false;
        }

        return Ok(new
        {
            userId = value,
            displayName = (string?)null,
            email = (string?)null,
            isAdministrator,
        });
    }
}
