using DotNetCloud.Core.Auth.Authorization;
using DotNetCloud.Core.Modules.Ui;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DotNetCloud.Core.Server.Controllers;

/// <summary>
/// Mobile direct-editing deep links: returns a short-lived, core-signed module editor URL for one
/// document.
/// </summary>
/// <remarks>
/// The mobile client opens the returned URL in an in-app webview with the module frame bridge. The
/// URL carries a short-lived frame ticket bound to the authenticated user and the module, so the
/// module's normal authorization still applies. Offline editing is not offered; the webview needs
/// network access to the core.
/// </remarks>
[ApiController]
[Route("api/v1/direct-editing")]
[Authorize(Policy = AuthorizationPolicies.RequireAuthenticated)]
public sealed class DirectEditingController : ApiControllerBase
{
    private readonly IDirectEditingLinkResolver _resolver;

    /// <summary>Initializes a new instance of the <see cref="DirectEditingController"/> class.</summary>
    /// <param name="resolver">Direct-editing link resolver.</param>
    public DirectEditingController(IDirectEditingLinkResolver resolver)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
    }

    /// <summary>Creates a short-lived editor URL for one module document.</summary>
    /// <param name="moduleId">The module id.</param>
    /// <param name="documentId">The module document / external id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The signed URL and its expiry.</returns>
    [HttpPost("{moduleId}/{documentId}")]
    public async Task<IActionResult> CreateAsync(
        string moduleId,
        string documentId,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetUserId(out var userId))
        {
            return Unauthorized(new { success = false, error = new { code = "INVALID_TOKEN", message = "Invalid token claims" } });
        }

        if (string.IsNullOrWhiteSpace(moduleId)
            || moduleId.Length > 200
            || moduleId.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch)))
        {
            return BadRequest(new { success = false, error = new { code = "INVALID_MODULE", message = "Invalid module id." } });
        }

        if (string.IsNullOrWhiteSpace(documentId)
            || documentId.Length > 200
            || documentId.Any(char.IsControl))
        {
            return BadRequest(new { success = false, error = new { code = "INVALID_DOCUMENT", message = "Invalid document id." } });
        }

        var result = await _resolver.ResolveAsync(userId, moduleId, documentId, cancellationToken);

        switch (result.Status)
        {
            case DirectEditingLinkStatus.Available when result.Link is not null:
                return Ok(new
                {
                    success = true,
                    data = new
                    {
                        url = result.Link.Url,
                        expiresAt = result.Link.ExpiresAtUtc.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                        moduleId = result.Link.ModuleId,
                        moduleName = result.Link.ModuleName,
                        documentId = result.Link.DocumentId,
                    },
                });

            case DirectEditingLinkStatus.InvalidDocument:
                return BadRequest(new
                {
                    success = false,
                    error = new { code = "INVALID_DOCUMENT", message = "The document id cannot be routed to the module." },
                });

            case DirectEditingLinkStatus.ModuleNotRunning:
                return StatusCode(
                    StatusCodes.Status503ServiceUnavailable,
                    new
                    {
                        success = false,
                        error = new { code = "MODULE_NOT_RUNNING", message = "The module is not running yet." },
                    });

            case DirectEditingLinkStatus.NoEditorRoute:
                return NotFound(new
                {
                    success = false,
                    error = new { code = "MODULE_NO_EDITOR_ROUTE", message = "The module does not declare an editor route." },
                });

            default:
                return NotFound(new
                {
                    success = false,
                    error = new { code = "MODULE_UNAVAILABLE", message = "The module is not installed or is disabled." },
                });
        }
    }
}
