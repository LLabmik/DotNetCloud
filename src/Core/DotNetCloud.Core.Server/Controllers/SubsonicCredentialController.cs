using DotNetCloud.Core.Auth.Authorization;
using DotNetCloud.Core.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DotNetCloud.Core.Server.Controllers;

/// <summary>
/// Lets a signed-in user create, inspect and revoke the app password their Subsonic client uses.
/// </summary>
/// <remarks>
/// The secret is a separate credential, not the account password. It is shown once on creation
/// and stored encrypted; a rotated secret immediately invalidates the previous one.
/// </remarks>
[ApiController]
[Route("api/v1/core/music/subsonic-credential")]
[Authorize(Policy = AuthorizationPolicies.RequireAuthenticated)]
public sealed class SubsonicCredentialController : ApiControllerBase
{
    private readonly ISubsonicCredentialService _credentials;
    private readonly ILogger<SubsonicCredentialController> _logger;

    /// <summary>Initializes a new instance of the <see cref="SubsonicCredentialController"/> class.</summary>
    /// <param name="credentials">Credential store.</param>
    /// <param name="logger">Logger.</param>
    public SubsonicCredentialController(
        ISubsonicCredentialService credentials,
        ILogger<SubsonicCredentialController> logger)
    {
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Gets whether a Subsonic credential exists. The secret itself is never returned.
    /// </summary>
    /// <returns>The credential status.</returns>
    [HttpGet]
    public async Task<IActionResult> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        if (!TryGetUserId(out var userId))
        {
            return Unauthorized(Error("INVALID_TOKEN", "Invalid token claims."));
        }

        var status = await _credentials.GetStatusAsync(userId, cancellationToken);
        return Ok(new { success = true, data = status });
    }

    /// <summary>
    /// Creates a new Subsonic credential and returns it once.
    /// </summary>
    /// <remarks>
    /// Use the returned value as the password in the Subsonic client, with the account username.
    /// Rotating replaces the previous credential immediately.
    /// </remarks>
    /// <returns>The new secret.</returns>
    [HttpPost]
    public async Task<IActionResult> RotateAsync(CancellationToken cancellationToken = default)
    {
        if (!TryGetUserId(out var userId))
        {
            return Unauthorized(Error("INVALID_TOKEN", "Invalid token claims."));
        }

        var secret = await _credentials.RotateAsync(userId, cancellationToken);

        _logger.LogInformation("Subsonic credential rotated for user {UserId}", userId);
        return Ok(new { success = true, data = secret });
    }

    /// <summary>
    /// Revokes the Subsonic credential.
    /// </summary>
    /// <returns>Whether a credential was removed.</returns>
    [HttpDelete]
    public async Task<IActionResult> RevokeAsync(CancellationToken cancellationToken = default)
    {
        if (!TryGetUserId(out var userId))
        {
            return Unauthorized(Error("INVALID_TOKEN", "Invalid token claims."));
        }

        var removed = await _credentials.RevokeAsync(userId, cancellationToken);
        if (!removed)
        {
            return NotFound(Error("CREDENTIAL_NOT_FOUND", "No Subsonic credential is configured."));
        }

        _logger.LogInformation("Subsonic credential revoked for user {UserId}", userId);
        return Ok(new { success = true, data = new { revoked = true } });
    }

    private static object Error(string code, string message) =>
        new { success = false, error = new { code, message } };
}
