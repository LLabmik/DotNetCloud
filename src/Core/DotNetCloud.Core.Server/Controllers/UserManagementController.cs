using DotNetCloud.Core.Auth.Authorization;
using DotNetCloud.Core.Auth.Extensions;
using DotNetCloud.Core.Auth.Security;
using DotNetCloud.Core.Auth.Services;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Data.Entities.Identity;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Security;
using DotNetCloud.Core.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;

namespace DotNetCloud.Core.Server.Controllers;

/// <summary>
/// User management endpoints for listing, viewing, updating, deleting, and managing user accounts.
/// </summary>
[ApiController]
[Route("api/v1/core/users")]
[Authorize]
public class UserManagementController : ApiControllerBase
{
    private readonly IUserManagementService _userManagementService;
    private readonly IFileValidationService _fileValidation;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IAuditLogger _auditLogger;
    private readonly ILogger<UserManagementController> _logger;
    private readonly IMemoryCache? _cache;
    private readonly IAccountCredentialInvalidator? _credentialInvalidator;
    private readonly IAdminEmailDispatcher? _adminEmail;

    /// <summary>
    /// Initializes a new instance of the <see cref="UserManagementController"/> class.
    /// </summary>
    public UserManagementController(
        IUserManagementService userManagementService,
        IFileValidationService fileValidation,
        UserManager<ApplicationUser> userManager,
        IAuditLogger auditLogger,
        ILogger<UserManagementController> logger,
        IMemoryCache? cache = null,
        IAccountCredentialInvalidator? credentialInvalidator = null,
        IAdminEmailDispatcher? adminEmail = null)
    {
        _userManagementService = userManagementService ?? throw new ArgumentNullException(nameof(userManagementService));
        _fileValidation = fileValidation ?? throw new ArgumentNullException(nameof(fileValidation));
        _userManager = userManager ?? throw new ArgumentNullException(nameof(userManager));
        _auditLogger = auditLogger ?? throw new ArgumentNullException(nameof(auditLogger));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _cache = cache;
        _credentialInvalidator = credentialInvalidator;
        _adminEmail = adminEmail;
    }

    private Task NotifyAdminEmailAsync(AdminEmailEvent adminEvent) =>
        _adminEmail is null ? Task.CompletedTask : _adminEmail.EnqueueAsync(adminEvent);

    private async Task<string> ResolveUserNameAsync(Guid userId)
    {
        var user = await _userManager.FindByIdAsync(userId.ToString());
        return string.IsNullOrWhiteSpace(user?.UserName) ? "(unknown)" : user!.UserName!;
    }

    /// <summary>
    /// List all users with optional pagination and filtering (admin only).
    /// </summary>
    /// <param name="query">Query parameters for pagination, search, and filtering.</param>
    /// <returns>A paginated list of users.</returns>
    [HttpGet]
    [Authorize(Policy = AuthorizationPolicies.RequireAdmin)]
    public async Task<IActionResult> ListUsersAsync([FromQuery] UserListQuery query)
    {
        var result = await _userManagementService.ListUsersAsync(query);

        _logger.LogInformation("Listed {Count} users (page {Page}/{TotalPages})",
            result.Items.Count, result.Page, result.TotalPages);

        return Ok(new
        {
            success = true,
            data = result,
            pagination = new
            {
                result.Page,
                result.PageSize,
                result.TotalCount,
                result.TotalPages,
            },
        });
    }

    /// <summary>
    /// Get details for a specific user.
    /// </summary>
    /// <param name="userId">The user's unique identifier.</param>
    /// <returns>The user details.</returns>
    [HttpGet("{userId:guid}")]
    public async Task<IActionResult> GetUserAsync(Guid userId)
    {
        // Non-admin users can only view their own profile
        if (!IsAdmin() && !IsCurrentUser(userId))
        {
            return Forbid();
        }

        var user = await _userManagementService.GetUserAsync(userId);
        if (user is null)
        {
            return NotFound(new { success = false, error = new { code = "USER_NOT_FOUND", message = "User not found." } });
        }

        return Ok(new { success = true, data = user });
    }

    /// <summary>
    /// Update a user's profile information.
    /// </summary>
    /// <param name="userId">The user's unique identifier.</param>
    /// <param name="dto">The update payload.</param>
    /// <returns>The updated user details.</returns>
    [HttpPut("{userId:guid}")]
    public async Task<IActionResult> UpdateUserAsync(Guid userId, [FromBody] UpdateUserDto dto)
    {
        // Non-admin users can only update their own profile and cannot change IsActive
        if (!IsAdmin())
        {
            if (!IsCurrentUser(userId))
            {
                return Forbid();
            }

            // Regular users cannot change their own active status
            dto.IsActive = null;

            // Regular users cannot set or clear their own email
            dto.Email = null;
        }

        try
        {
            var user = await _userManagementService.UpdateUserAsync(userId, dto);
            if (user is null)
            {
                return NotFound(new { success = false, error = new { code = "USER_NOT_FOUND", message = "User not found." } });
            }

            await _auditLogger.LogAsync(new AuditEntry
            {
                Caller = BuildCaller(),
                ModuleId = "dotnetcloud.core",
                Action = AuditAction.Update,
                EntityType = "User",
                EntityId = userId,
                Description = "user-updated",
            });
            _logger.LogInformation("User {UserId} updated", userId);
            return Ok(new { success = true, data = user });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { success = false, error = new { code = "UPDATE_FAILED", message = ex.Message } });
        }
    }

    /// <summary>
    /// Delete a user account (admin only).
    /// </summary>
    /// <param name="userId">The user's unique identifier.</param>
    /// <returns>Confirmation that the user was deleted.</returns>
    [HttpDelete("{userId:guid}")]
    [Authorize(Policy = AuthorizationPolicies.RequireAdmin)]
    public async Task<IActionResult> DeleteUserAsync(Guid userId)
    {
        // Prevent self-deletion
        if (IsCurrentUser(userId))
        {
            return BadRequest(new { success = false, error = new { code = "CANNOT_DELETE_SELF", message = "Cannot delete your own account." } });
        }

        // Record which administrator performed the deletion so the notification email can name them.
        Guid? deletedByUserId = TryGetUserId(out var actorId) && actorId != Guid.Empty ? actorId : null;
        var deletedByUserName = deletedByUserId is { } actor
            ? await ResolveUserNameAsync(actor)
            : null;

        var deleted = await _userManagementService.DeleteUserAsync(userId, deletedByUserId, deletedByUserName);
        if (!deleted)
        {
            return NotFound(new { success = false, error = new { code = "USER_NOT_FOUND", message = "User not found." } });
        }

        await _auditLogger.LogAsync(new AuditEntry
        {
            Caller = BuildCaller(),
            ModuleId = "dotnetcloud.core",
            Action = AuditAction.Delete,
            EntityType = "User",
            EntityId = userId,
            Description = "user-deleted-by-admin",
        });
        _logger.LogInformation("User {UserId} deleted by admin", userId);
        return Ok(new { success = true, message = "User deleted successfully." });
    }

    /// <summary>
    /// Disable a user account, preventing login (admin only).
    /// </summary>
    /// <param name="userId">The user's unique identifier.</param>
    /// <returns>Confirmation that the user was disabled.</returns>
    [HttpPost("{userId:guid}/disable")]
    [Authorize(Policy = AuthorizationPolicies.RequireAdmin)]
    public async Task<IActionResult> DisableUserAsync(Guid userId)
    {
        // Prevent self-disable
        if (IsCurrentUser(userId))
        {
            return BadRequest(new { success = false, error = new { code = "CANNOT_DISABLE_SELF", message = "Cannot disable your own account." } });
        }

        var disabled = await _userManagementService.DisableUserAsync(userId);
        if (!disabled)
        {
            return NotFound(new { success = false, error = new { code = "USER_NOT_FOUND", message = "User not found." } });
        }

        await _auditLogger.LogAsync(new AuditEntry
        {
            Caller = BuildCaller(),
            ModuleId = "dotnetcloud.core",
            Action = AuditAction.Update,
            EntityType = "User",
            EntityId = userId,
            Description = "user-disabled-by-admin",
        });
        _logger.LogInformation("User {UserId} disabled by admin", userId);
        await NotifyAdminEmailAsync(await BuildUserLifecycleEventAsync(
            userId, AdminEmailEventKeys.UserDisabled, "User account disabled", "was disabled by an administrator"));
        return Ok(new { success = true, message = "User disabled successfully." });
    }

    /// <summary>
    /// Enable a previously disabled user account (admin only).
    /// </summary>
    /// <param name="userId">The user's unique identifier.</param>
    /// <returns>Confirmation that the user was enabled.</returns>
    [HttpPost("{userId:guid}/enable")]
    [Authorize(Policy = AuthorizationPolicies.RequireAdmin)]
    public async Task<IActionResult> EnableUserAsync(Guid userId)
    {
        var enabled = await _userManagementService.EnableUserAsync(userId);
        if (!enabled)
        {
            return NotFound(new { success = false, error = new { code = "USER_NOT_FOUND", message = "User not found." } });
        }

        await _auditLogger.LogAsync(new AuditEntry
        {
            Caller = BuildCaller(),
            ModuleId = "dotnetcloud.core",
            Action = AuditAction.Update,
            EntityType = "User",
            EntityId = userId,
            Description = "user-enabled-by-admin",
        });
        _logger.LogInformation("User {UserId} enabled by admin", userId);
        await NotifyAdminEmailAsync(await BuildUserLifecycleEventAsync(
            userId, AdminEmailEventKeys.UserEnabled, "User account enabled", "was re-enabled by an administrator"));
        return Ok(new { success = true, message = "User enabled successfully." });
    }

    /// <summary>
    /// Reset a user's password (admin only, no current password required).
    /// </summary>
    /// <param name="userId">The user's unique identifier.</param>
    /// <param name="request">The new password request.</param>
    /// <returns>Confirmation that the password was reset.</returns>
    [HttpPost("{userId:guid}/reset-password")]
    [Authorize(Policy = AuthorizationPolicies.RequireAdmin)]
    public async Task<IActionResult> AdminResetPasswordAsync(Guid userId, [FromBody] AdminResetPasswordRequest request)
    {
        var reset = await _userManagementService.AdminResetPasswordAsync(userId, request);
        if (!reset)
        {
            return BadRequest(new { success = false, error = new { code = "ADMIN_PASSWORD_RESET_FAILED", message = "Password reset failed. User may not exist or password does not meet requirements." } });
        }

        await _auditLogger.LogAsync(new AuditEntry
        {
            Caller = BuildCaller(),
            ModuleId = "dotnetcloud.core",
            Action = AuditAction.Update,
            EntityType = "User",
            EntityId = userId,
            Description = "admin-password-reset",
        });
        _logger.LogInformation("Admin reset password for user {UserId}", userId);
        await NotifyAdminEmailAsync(await BuildUserLifecycleEventAsync(
            userId, AdminEmailEventKeys.UserPasswordReset, "User password reset", "had its password reset by an administrator"));
        return Ok(new { success = true, message = "Password reset successfully." });
    }

    // ---------------------------------------------------------------------------
    // Roles
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Sets the system roles for a user (replaces all existing role assignments).
    /// Only the "Administrator" role is supported as a system role.
    /// </summary>
    [HttpPut("{userId:guid}/roles")]
    [Authorize(Policy = AuthorizationPolicies.RequireAdmin)]
    public async Task<IActionResult> SetUserRolesAsync(Guid userId, [FromBody] SetUserRolesDto dto)
    {
        var user = await _userManager.FindByIdAsync(userId.ToString());
        if (user is null)
            return NotFound(new { success = false, error = new { code = "USER_NOT_FOUND", message = "User not found." } });

        // Prevent self-demotion
        if (IsCurrentUser(userId) && (dto.Roles is null || !dto.Roles.Contains(SystemRoleNames.Administrator)))
            return BadRequest(new { success = false, error = new { code = "CANNOT_DEMOTE_SELF", message = "Cannot remove your own administrator role." } });

        var currentRoles = await _userManager.GetRolesAsync(user);
        var targetRoles = dto.Roles?.Distinct(StringComparer.OrdinalIgnoreCase).ToList() ?? new List<string>();

        // Only allow the Administrator role as a system role
        var validTarget = targetRoles.Where(r => string.Equals(r, SystemRoleNames.Administrator, StringComparison.OrdinalIgnoreCase)).ToList();

        var toRemove = currentRoles.Except(validTarget, StringComparer.OrdinalIgnoreCase).ToList();
        var toAdd = validTarget.Except(currentRoles, StringComparer.OrdinalIgnoreCase).ToList();

        if (toRemove.Count > 0)
            await _userManager.RemoveFromRolesAsync(user, toRemove);
        if (toAdd.Count > 0)
            await _userManager.AddToRolesAsync(user, toAdd);

        _logger.LogInformation("Roles updated for user {UserId}: added [{Added}], removed [{Removed}]",
            userId,
            LogSanitizer.Sanitize(string.Join(", ", toAdd)),
            LogSanitizer.Sanitize(string.Join(", ", toRemove)));

        if (toAdd.Count > 0 || toRemove.Count > 0)
        {
            await AuditRoleChangeAsync(userId, toAdd, toRemove);
            await NotifyAdminEmailAsync(await BuildRoleChangeEventAsync(userId, toAdd, toRemove));
        }

        await InvalidateAuthorizationCacheAsync(userId);

        return Ok(new
        {
            success = true,
            data = new { roles = await _userManager.GetRolesAsync(user) }
        });
    }

    /// <summary>
    /// Builds the administrator email event for a user lifecycle action (disabled, enabled, password reset).
    /// </summary>
    private async Task<AdminEmailEvent> BuildUserLifecycleEventAsync(
        Guid userId, string eventKey, string title, string predicate)
    {
        var userName = await ResolveUserNameAsync(userId);
        return new AdminEmailEvent
        {
            EventKey = eventKey,
            Group = AdminEmailGroup.Users,
            Title = title,
            Summary = $"The user account '{userName}' {predicate}.",
            DetailRows =
            [
                new AdminEmailDetailRow("Username", userName),
                new AdminEmailDetailRow("User ID", userId.ToString()),
            ],
            ActionUrl = $"/admin/users/{userId}",
        };
    }

    /// <summary>Audits a system-role change (the administrator role grant/revoke gap).</summary>
    private async Task AuditRoleChangeAsync(Guid userId, IReadOnlyList<string> added, IReadOnlyList<string> removed)
    {
        await _auditLogger.LogAsync(new AuditEntry
        {
            Caller = BuildCaller(),
            ModuleId = "dotnetcloud.core",
            Action = AuditAction.Update,
            EntityType = "User",
            EntityId = userId,
            Description = $"user-roles-changed:added=[{LogSanitizer.Sanitize(string.Join(",", added))}]:removed=[{LogSanitizer.Sanitize(string.Join(",", removed))}]",
        });
    }

    /// <summary>Builds the administrator email event for a system-role change.</summary>
    private async Task<AdminEmailEvent> BuildRoleChangeEventAsync(
        Guid userId, IReadOnlyList<string> added, IReadOnlyList<string> removed)
    {
        var userName = await ResolveUserNameAsync(userId);
        var changes = new List<string>();
        if (added.Count > 0)
        {
            changes.Add($"granted: {string.Join(", ", added)}");
        }

        if (removed.Count > 0)
        {
            changes.Add($"revoked: {string.Join(", ", removed)}");
        }

        return new AdminEmailEvent
        {
            EventKey = AdminEmailEventKeys.UserRolesChanged,
            Group = AdminEmailGroup.Users,
            Title = "Administrator role changed",
            Summary = $"System roles for the account '{userName}' changed ({string.Join("; ", changes)}).",
            DetailRows =
            [
                new AdminEmailDetailRow("Username", userName),
                new AdminEmailDetailRow("Roles granted", added.Count > 0 ? string.Join(", ", added) : "(none)"),
                new AdminEmailDetailRow("Roles revoked", removed.Count > 0 ? string.Join(", ", removed) : "(none)"),
            ],
            ActionUrl = $"/admin/users/{userId}",
        };
    }

    /// <summary>
    /// Evicts the cached per-user claims and invalidates the user's existing tokens and cookie
    /// tickets, so a role removal takes effect immediately instead of after the 5-minute cache TTL.
    /// </summary>
    private async Task InvalidateAuthorizationCacheAsync(Guid userId)
    {
        _cache?.Remove(DotNetCloudClaimsTransformation.GetCacheKey(userId.ToString()));

        if (_credentialInvalidator is not null)
        {
            await _credentialInvalidator.InvalidateAsync(
                userId, "role changed", HttpContext.RequestAborted);
        }
    }

    /// <summary>
    /// Removes a single system role from a user.
    /// </summary>
    [HttpDelete("{userId:guid}/roles/{roleName}")]
    [Authorize(Policy = AuthorizationPolicies.RequireAdmin)]
    public async Task<IActionResult> RemoveUserRoleAsync(Guid userId, string roleName)
    {
        var user = await _userManager.FindByIdAsync(userId.ToString());
        if (user is null)
            return NotFound(new { success = false, error = new { code = "USER_NOT_FOUND", message = "User not found." } });

        // Prevent self-demotion
        if (IsCurrentUser(userId) && string.Equals(roleName, SystemRoleNames.Administrator, StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { success = false, error = new { code = "CANNOT_DEMOTE_SELF", message = "Cannot remove your own administrator role." } });

        var result = await _userManager.RemoveFromRoleAsync(user, roleName);
        if (!result.Succeeded)
        {
            var errors = string.Join(", ", result.Errors.Select(e => e.Description));
            return BadRequest(new { success = false, error = new { code = "ROLE_REMOVE_FAILED", message = errors } });
        }

        _logger.LogInformation("Role '{Role}' removed from user {UserId}", LogSanitizer.Sanitize(roleName), userId);

        await AuditRoleChangeAsync(userId, [], [roleName]);
        await NotifyAdminEmailAsync(await BuildRoleChangeEventAsync(userId, [], [roleName]));

        await InvalidateAuthorizationCacheAsync(userId);

        return Ok(new
        {
            success = true,
            data = new { roles = await _userManager.GetRolesAsync(user) }
        });
    }

    // ---------------------------------------------------------------------------
    // Avatar
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Upload an avatar image for a user. Non-admin users can only upload for themselves.
    /// </summary>
    /// <param name="userId">The user's unique identifier.</param>
    /// <param name="file">The avatar image file.</param>
    /// <returns>The updated avatar URL.</returns>
    [HttpPost("{userId:guid}/avatar")]
    [RequestSizeLimit(5 * 1024 * 1024)] // 5 MB
    [RequestFormLimits(MultipartBodyLengthLimit = 5 * 1024 * 1024)]
    public async Task<IActionResult> UploadAvatarAsync(Guid userId, IFormFile file)
    {
        if (!IsAdmin() && !IsCurrentUser(userId))
        {
            return Forbid();
        }

        if (file is null || file.Length == 0)
        {
            return BadRequest(new { success = false, error = new { code = "NO_FILE", message = "No file provided." } });
        }

        var validation = _fileValidation.Validate(file, AllowedFileTypes.AvatarTypes);
        if (!validation.IsValid)
        {
            return BadRequest(new { success = false, error = new { code = validation.ErrorCode, message = validation.ErrorMessage } });
        }

        try
        {
            var avatarDir = GetAvatarStoragePath();
            Directory.CreateDirectory(avatarDir);

            // Delete existing avatar files for this user
            foreach (var existing in Directory.GetFiles(avatarDir, $"{userId}.*"))
            {
                System.IO.File.Delete(existing);
            }

            var ext = Path.GetExtension(file.FileName);
            if (string.IsNullOrWhiteSpace(ext))
            {
                ext = file.ContentType switch
                {
                    "image/jpeg" => ".jpg",
                    "image/png" => ".png",
                    "image/gif" => ".gif",
                    "image/webp" => ".webp",
                    _ => ".jpg",
                };
            }

            var fileName = $"{userId}{ext}";
            var filePath = Path.Combine(avatarDir, fileName);

            using (var stream = new FileStream(filePath, FileMode.Create))
            {
                await file.CopyToAsync(stream);
            }

            // Update the user's AvatarUrl to point to the serve endpoint
            var avatarUrl = $"/api/v1/core/users/{userId}/avatar";
            await _userManagementService.UpdateUserAsync(userId, new UpdateUserDto { AvatarUrl = avatarUrl });

            await _auditLogger.LogAsync(new AuditEntry
            {
                Caller = BuildCaller(),
                ModuleId = "dotnetcloud.core",
                Action = AuditAction.Update,
                EntityType = "User",
                EntityId = userId,
                Description = "avatar-uploaded",
            });
            _logger.LogInformation("Avatar uploaded for user {UserId}", userId);
            return Ok(new { success = true, data = new { avatarUrl } });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to upload avatar for user {UserId}", userId);
            return StatusCode(500, new { success = false, error = new { code = "UPLOAD_FAILED", message = "Failed to upload avatar." } });
        }
    }

    /// <summary>
    /// Get a user's avatar image.
    /// </summary>
    /// <param name="userId">The user's unique identifier.</param>
    /// <returns>The avatar image file.</returns>
    [HttpGet("{userId:guid}/avatar")]
    [AllowAnonymous]
    public IActionResult GetAvatar(Guid userId)
    {
        var avatarDir = GetAvatarStoragePath();
        var files = Directory.Exists(avatarDir)
            ? Directory.GetFiles(avatarDir, $"{userId}.*")
            : [];

        if (files.Length == 0)
        {
            return NotFound(new { success = false, error = new { code = "NO_AVATAR", message = "No avatar found." } });
        }

        var avatarPath = files[0];
        var ext = Path.GetExtension(avatarPath).ToLowerInvariant();
        var contentType = ext switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            _ => "application/octet-stream",
        };

        var stream = new FileStream(avatarPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return File(stream, contentType, enableRangeProcessing: true);
    }

    /// <summary>
    /// Delete a user's avatar. Non-admin users can only delete their own avatar.
    /// </summary>
    /// <param name="userId">The user's unique identifier.</param>
    /// <returns>Confirmation that the avatar was deleted.</returns>
    [HttpDelete("{userId:guid}/avatar")]
    public async Task<IActionResult> DeleteAvatarAsync(Guid userId)
    {
        if (!IsAdmin() && !IsCurrentUser(userId))
        {
            return Forbid();
        }

        var avatarDir = GetAvatarStoragePath();
        if (Directory.Exists(avatarDir))
        {
            foreach (var existing in Directory.GetFiles(avatarDir, $"{userId}.*"))
            {
                System.IO.File.Delete(existing);
            }
        }

        await _userManagementService.UpdateUserAsync(userId, new UpdateUserDto { AvatarUrl = null });

        await _auditLogger.LogAsync(new AuditEntry
        {
            Caller = BuildCaller(),
            ModuleId = "dotnetcloud.core",
            Action = AuditAction.Delete,
            EntityType = "User",
            EntityId = userId,
            Description = "avatar-deleted",
        });
        _logger.LogInformation("Avatar deleted for user {UserId}", userId);
        return Ok(new { success = true, message = "Avatar deleted." });
    }

    // ---------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------

    private static string GetAvatarStoragePath()
    {
        var dataDir = Environment.GetEnvironmentVariable("DOTNETCLOUD_DATA_DIR");
        return !string.IsNullOrWhiteSpace(dataDir)
            ? Path.Combine(dataDir, "avatars")
            : Path.Combine(Directory.GetCurrentDirectory(), "storage", "avatars");
    }


    private bool IsCurrentUser(Guid userId)
    {
        return TryGetUserId(out var currentUserId) && currentUserId == userId;
    }

    private bool IsAdmin() => User.IsSystemAdmin();

    private CallerContext BuildCaller()
    {
        if (!TryGetUserId(out var userId) || userId == Guid.Empty)
            return CallerContext.CreateSystemContext();

        var roles = User.FindAll("role")
            .Concat(User.FindAll(System.Security.Claims.ClaimTypes.Role))
            .Select(c => c.Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new CallerContext(userId, roles, CallerType.User);
    }
}
