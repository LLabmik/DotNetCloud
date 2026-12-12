using Microsoft.AspNetCore.Mvc;

namespace DotNetCloud.Core.Server.Controllers;

/// <summary>
/// Base class for API controllers. Holds the single "current user id from claims" helper that ten
/// controllers used to carry their own copy of.
/// </summary>
/// <remarks>
/// Claim handling is security code: a change to which claim is trusted must not have to be made in
/// ten places. No <c>[ApiController]</c> attribute is applied here on purpose — each controller
/// keeps its own attributes and routing behaviour unchanged.
/// </remarks>
public abstract class ApiControllerBase : ControllerBase
{
    /// <summary>
    /// Resolves the signed-in user's id from the <c>sub</c> claim, falling back to the standard
    /// name-identifier claim.
    /// </summary>
    /// <param name="userId">The parsed user id, or <see cref="Guid.Empty"/> when absent or invalid.</param>
    /// <returns><see langword="true"/> when a valid id was found.</returns>
    protected bool TryGetUserId(out Guid userId)
    {
        var claimValue = User.FindFirst("sub")?.Value
            ?? User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;

        userId = Guid.Empty;
        return claimValue is not null && Guid.TryParse(claimValue, out userId);
    }
}
