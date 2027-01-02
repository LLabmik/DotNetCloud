using DotNetCloud.Core.Auth.Authorization;
using DotNetCloud.Core.Auth.Services;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Data.Entities.Identity;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace DotNetCloud.Core.Server.Controllers;

/// <summary>
/// Administrator email notification settings: read, save and send a test email.
/// </summary>
/// <remarks>
/// The SMTP password is write-only: it is never returned by <c>GET</c>, never logged and never
/// included in the audit description. A blank password on <c>PUT</c> keeps the stored one.
/// </remarks>
[ApiController]
[Route("api/v1/core/admin/email-notifications")]
[Authorize(Policy = AuthorizationPolicies.RequireAdmin)]
public class AdminEmailNotificationsController : ApiControllerBase
{
    private readonly IAdminEmailSettingsProvider _settingsProvider;
    private readonly IAdminEmailTestSender _testSender;
    private readonly IAuditLogger _auditLogger;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ILogger<AdminEmailNotificationsController> _logger;

    /// <summary>Initializes a new instance of <see cref="AdminEmailNotificationsController"/>.</summary>
    public AdminEmailNotificationsController(
        IAdminEmailSettingsProvider settingsProvider,
        IAdminEmailTestSender testSender,
        IAuditLogger auditLogger,
        UserManager<ApplicationUser> userManager,
        ILogger<AdminEmailNotificationsController> logger)
    {
        _settingsProvider = settingsProvider ?? throw new ArgumentNullException(nameof(settingsProvider));
        _testSender = testSender ?? throw new ArgumentNullException(nameof(testSender));
        _auditLogger = auditLogger ?? throw new ArgumentNullException(nameof(auditLogger));
        _userManager = userManager ?? throw new ArgumentNullException(nameof(userManager));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Gets the effective administrator email notification settings (no password).
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    [HttpGet]
    public async Task<IActionResult> GetAsync(CancellationToken cancellationToken)
    {
        var settings = await _settingsProvider.GetSettingsAsync(cancellationToken);
        return Ok(new { success = true, data = settings });
    }

    /// <summary>
    /// Validates and stores the administrator email notification settings.
    /// </summary>
    /// <param name="dto">The submitted settings.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    [HttpPut]
    public async Task<IActionResult> UpdateAsync(
        [FromBody] AdminEmailSettingsUpdateDto dto,
        CancellationToken cancellationToken)
    {
        if (dto is null)
        {
            return BadRequest(Error("ADMIN_EMAIL_INVALID", "A settings payload is required."));
        }

        var validationError = AdminEmailSettingsValidator.Validate(dto);
        if (validationError is not null)
        {
            return BadRequest(Error("ADMIN_EMAIL_INVALID", validationError));
        }

        IReadOnlyList<string> changedKeys;
        try
        {
            changedKeys = await _settingsProvider.SaveAsync(dto, cancellationToken);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(Error("ADMIN_EMAIL_INVALID", ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return StatusCode(
                StatusCodes.Status500InternalServerError,
                Error("ADMIN_EMAIL_SAVE_FAILED", ex.Message));
        }

        // One audit entry per changed key; the value (and especially the password) is never recorded.
        foreach (var key in changedKeys)
        {
            await _auditLogger.LogAsync(new AuditEntry
            {
                Caller = BuildCaller(),
                ModuleId = "dotnetcloud.core",
                Action = AuditAction.Update,
                EntityType = "AdminEmailSettings",
                EntityId = Guid.CreateVersion7(),
                Description = $"admin-email-setting:{key}",
            }, cancellationToken);
        }

        _logger.LogInformation(
            "Administrator email settings updated ({Count} key(s) changed).",
            changedKeys.Count);

        var settings = await _settingsProvider.GetSettingsAsync(cancellationToken);
        return Ok(new { success = true, data = settings });
    }

    /// <summary>
    /// Sends a test email to the calling administrator only. Requires SMTP to be configured
    /// (<see cref="AdminEmailSettingsDto.IsConfigured"/>); the master switch may still be off.
    /// Rate-limited to one attempt per minute per administrator.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    [HttpPost("test")]
    public async Task<IActionResult> SendTestAsync(CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var adminId) || adminId == Guid.Empty)
        {
            return Unauthorized(Error("UNAUTHORIZED", "User identity could not be determined."));
        }

        var user = await _userManager.FindByIdAsync(adminId.ToString());
        if (user is null || string.IsNullOrWhiteSpace(user.Email))
        {
            return BadRequest(Error(
                "ADMIN_EMAIL_NO_ADDRESS",
                "Your administrator account has no email address, so a test email cannot be sent."));
        }

        var settings = await _settingsProvider.GetSettingsAsync(cancellationToken);
        if (!settings.IsConfigured)
        {
            return BadRequest(Error(
                "ADMIN_EMAIL_NOT_CONFIGURED",
                "SMTP is not configured yet. Save the SMTP host and From address first."));
        }

        var result = await _testSender.SendTestAsync(adminId, user.Email.Trim(), cancellationToken);
        if (result.RateLimited)
        {
            return StatusCode(
                StatusCodes.Status429TooManyRequests,
                Error("ADMIN_EMAIL_TEST_RATE_LIMITED", result.Message));
        }

        return Ok(new { success = true, data = result });
    }

    private static object Error(string code, string message) =>
        new { success = false, error = new { code, message } };

    private CallerContext BuildCaller()
    {
        if (!TryGetUserId(out var userId) || userId == Guid.Empty)
        {
            return CallerContext.CreateSystemContext();
        }

        var roles = User.FindAll("role")
            .Concat(User.FindAll(System.Security.Claims.ClaimTypes.Role))
            .Select(c => c.Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new CallerContext(userId, roles, CallerType.User);
    }
}
