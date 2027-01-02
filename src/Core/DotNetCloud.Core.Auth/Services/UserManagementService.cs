using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Identity;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Events;
using DotNetCloud.Core.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Auth.Services;

/// <summary>
/// Implements <see cref="IUserManagementService"/> using ASP.NET Core Identity.
/// </summary>
public sealed class UserManagementService : IUserManagementService
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IEventBus _eventBus;
    private readonly IAccountCredentialInvalidator _credentialInvalidator;
    private readonly ILogger<UserManagementService> _logger;
    private readonly CoreDbContext? _dbContext;
    private readonly IUserStore<ApplicationUser>? _userStore;

    /// <summary>
    /// Initializes a new instance of the <see cref="UserManagementService"/>.
    /// </summary>
    public UserManagementService(
        UserManager<ApplicationUser> userManager,
        IEventBus eventBus,
        IAccountCredentialInvalidator credentialInvalidator,
        ILogger<UserManagementService> logger,
        CoreDbContext? dbContext = null,
        IUserStore<ApplicationUser>? userStore = null)
    {
        _userManager = userManager;
        _eventBus = eventBus;
        _credentialInvalidator = credentialInvalidator;
        _logger = logger;
        _dbContext = dbContext;
        _userStore = userStore;
    }

    /// <inheritdoc/>
    public async Task<PaginatedResult<UserDto>> ListUsersAsync(UserListQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);

        var usersQuery = _userManager.Users.AsNoTracking();

        // Filter by active status
        if (query.IsActive.HasValue)
        {
            usersQuery = usersQuery.Where(u => u.IsActive == query.IsActive.Value);
        }

        // Search by username, email, or display name
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim();
            usersQuery = usersQuery.Where(u =>
                u.UserName!.Contains(search) ||
                u.Email!.Contains(search) ||
                u.DisplayName.Contains(search));
        }

        // Sort
        usersQuery = query.SortBy?.ToLowerInvariant() switch
        {
            "displayname" => query.SortDirection?.Equals("desc", StringComparison.OrdinalIgnoreCase) == true
                ? usersQuery.OrderByDescending(u => u.DisplayName)
                : usersQuery.OrderBy(u => u.DisplayName),
            "createdat" => query.SortDirection?.Equals("desc", StringComparison.OrdinalIgnoreCase) == true
                ? usersQuery.OrderByDescending(u => u.CreatedAt)
                : usersQuery.OrderBy(u => u.CreatedAt),
            "lastloginat" => query.SortDirection?.Equals("desc", StringComparison.OrdinalIgnoreCase) == true
                ? usersQuery.OrderByDescending(u => u.LastLoginAt)
                : usersQuery.OrderBy(u => u.LastLoginAt),
            _ => query.SortDirection?.Equals("desc", StringComparison.OrdinalIgnoreCase) == true
                ? usersQuery.OrderByDescending(u => u.UserName)
                : usersQuery.OrderBy(u => u.UserName),
        };

        var totalCount = await usersQuery.CountAsync();

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);

        var users = await usersQuery
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        // One query for the whole page instead of one Identity role query per user. The admin list
        // can hold 100 users, which used to mean 100 extra round trips on every page open.
        Dictionary<Guid, IList<string>>? rolesByUser = null;
        if (_dbContext is not null && users.Count > 0)
        {
            var userIds = users.Select(u => u.Id).ToList();
            var roleRows = await _dbContext.UserRoles
                .AsNoTracking()
                .Where(ur => userIds.Contains(ur.UserId))
                .Join(
                    _dbContext.Roles.AsNoTracking(),
                    ur => ur.RoleId,
                    role => role.Id,
                    (ur, role) => new { ur.UserId, role.Name })
                .ToListAsync();

            rolesByUser = roleRows
                .GroupBy(row => row.UserId)
                .ToDictionary(
                    group => group.Key,
                    group => (IList<string>)group
                        .Where(row => !string.IsNullOrEmpty(row.Name))
                        .Select(row => row.Name!)
                        .ToList());
        }

        var items = new List<UserDto>(users.Count);
        foreach (var user in users)
        {
            var roles = rolesByUser is not null && rolesByUser.TryGetValue(user.Id, out var loaded)
                ? loaded
                : await _userManager.GetRolesAsync(user);
            items.Add(MapToDto(user, roles));
        }

        return new PaginatedResult<UserDto>
        {
            Items = items.AsReadOnly(),
            TotalCount = totalCount,
            Page = page,
            PageSize = pageSize,
        };
    }

    /// <inheritdoc/>
    public async Task<UserDto?> GetUserAsync(Guid userId)
    {
        var user = await _userManager.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            return null;
        }

        var roles = await _userManager.GetRolesAsync(user);
        return MapToDto(user, roles);
    }

    /// <inheritdoc/>
    public async Task<UserDto?> UpdateUserAsync(Guid userId, UpdateUserDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);

        var user = await _userManager.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            return null;
        }

        if (dto.DisplayName is not null)
        {
            // A display name is the name other users see; never allow it to be blank.
            // Falling back to the username guarantees everyone always has a visible name.
            var newDisplayName = string.IsNullOrWhiteSpace(dto.DisplayName)
                ? user.UserName!
                : dto.DisplayName.Trim();

            // Display names must be unique (case-insensitive) so users aren't confused.
            var displayNameTaken = _userManager.Users.Any(u =>
                u.Id != user.Id &&
                u.DisplayName.ToLower() == newDisplayName.ToLower());

            if (displayNameTaken)
            {
                _logger.LogWarning(
                    "Failed to update user {UserId}: display name {DisplayName} already in use",
                    userId,
                    LogSanitizer.Sanitize(newDisplayName));
                throw new InvalidOperationException(
                    $"Display name '{newDisplayName}' is already in use. Please choose a different display name.");
            }

            user.DisplayName = newDisplayName;
        }

        if (dto.AvatarUrl is not null)
        {
            user.AvatarUrl = dto.AvatarUrl;
        }

        if (dto.Locale is not null)
        {
            user.Locale = dto.Locale;
        }

        if (dto.Timezone is not null)
        {
            user.Timezone = dto.Timezone;
        }

        if (dto.IsActive.HasValue)
        {
            user.IsActive = dto.IsActive.Value;
        }

        // Email semantics: null = leave unchanged; empty/whitespace = clear; else set (validated unique).
        // UserManager.UpdateAsync does NOT re-normalize the email, so always update NormalizedEmail
        // alongside Email or uniqueness checks and lookups will break.
        if (dto.Email is not null)
        {
            user.Email = string.IsNullOrWhiteSpace(dto.Email) ? null : dto.Email.Trim();
            user.NormalizedEmail = _userManager.NormalizeEmail(user.Email);
        }

        var result = await _userManager.UpdateAsync(user);
        if (!result.Succeeded)
        {
            var errors = string.Join(", ", result.Errors.Select(e => $"{e.Code}: {e.Description}"));
            _logger.LogWarning("Failed to update user {UserId}: {Errors}", userId, errors);
            throw new InvalidOperationException($"Failed to update user: {errors}");
        }

        _logger.LogInformation("User {UserId} updated", userId);
        var roles = await _userManager.GetRolesAsync(user);
        return MapToDto(user, roles);
    }

    /// <inheritdoc/>
    public async Task<bool> DeleteUserAsync(
        Guid userId,
        Guid? deletedByUserId = null,
        string? deletedByUserName = null)
    {
        var user = await _userManager.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            return false;
        }

        // Revoke first: once the row is gone the tokens would otherwise stay valid until expiry.
        await _credentialInvalidator.InvalidateAsync(userId, "account deleted");

        // CoreDbContext defaults to NoTracking, so the read above handed back a detached instance.
        // InvalidateAsync rolls the security stamp through the same scoped UserManager, which leaves
        // a *tracked* ApplicationUser for this key in its change tracker. Deleting the detached
        // instance makes EF attach a second copy with the same key and throws
        // "another instance with the same key value for {'Id'} is already being tracked".
        // FindByIdAsync returns the tracked instance when one exists, so re-read before deleting.
        var userToDelete = await _userManager.FindByIdAsync(userId.ToString()) ?? user;

        // CoreDbContext is registered as transient (Blazor Server workaround), so the injected
        // _dbContext and the context behind UserManager's UserStore are usually two different
        // instances on two different connections. Clean up on the store's own context so the
        // restricted references and the identity delete share one connection and transaction:
        // a cleanup transaction on the other connection holds a FK KEY SHARE lock on the user
        // row and deadlocks the DELETE until the command timeout.
        var storeContext = TryGetUserStoreContext(_userStore);
        var cleanupContext = storeContext ?? _dbContext;

        IdentityResult result;
        if (cleanupContext is null)
        {
            result = await _userManager.DeleteAsync(userToDelete);
        }
        else if (storeContext is not null)
        {
            result = await DeleteWithRestrictedReferenceCleanupAsync(storeContext, userToDelete, userId);
        }
        else
        {
            // The cleanup context is not the store's context (custom store), so the two cannot
            // share a transaction. Commit the cleanup first — SaveChanges releases the FK locks
            // on the user row — then delete through the UserManager.
            await RemoveRestrictedUserReferencesAsync(cleanupContext, userId);
            result = await _userManager.DeleteAsync(userToDelete);
        }

        if (!result.Succeeded)
        {
            var errors = string.Join(", ", result.Errors.Select(e => $"{e.Code}: {e.Description}"));
            _logger.LogWarning("Failed to delete user {UserId}: {Errors}", userId, errors);
            return false;
        }

        _logger.LogInformation("User {UserId} deleted", userId);

        // Publish event so modules can clean up user data (e.g., Files quota, sync devices, etc.)
        try
        {
            await _eventBus.PublishAsync(new UserDeletedEvent
            {
                EventId = Guid.CreateVersion7(),
                CreatedAt = DateTime.UtcNow,
                UserId = userId,
                UserName = userToDelete.UserName,
                DeletedAt = DateTime.UtcNow,
                DeletedByUserId = deletedByUserId,
                DeletedByUserName = deletedByUserName
            }, CallerContext.CreateSystemContext(), CancellationToken.None);
        }
        catch (Exception ex)
        {
            // Event publishing is best-effort; don't fail the deletion if publishing fails
            _logger.LogError(ex, "Failed to publish UserDeletedEvent for user {UserId}", userId);
        }

        return true;
    }

    /// <summary>
    /// Gets the <see cref="CoreDbContext"/> the Identity user store is bound to, when the store
    /// is the standard Entity Framework store.
    /// </summary>
    /// <param name="userStore">The Identity user store registered for <see cref="ApplicationUser"/>.</param>
    /// <returns>The store's database context, or <c>null</c> for a custom store.</returns>
    private static CoreDbContext? TryGetUserStoreContext(IUserStore<ApplicationUser>? userStore)
        => userStore is UserStore<ApplicationUser, ApplicationRole, CoreDbContext, Guid,
            IdentityUserClaim<Guid>, IdentityUserRole<Guid>, IdentityUserLogin<Guid>,
            IdentityUserToken<Guid>, IdentityRoleClaim<Guid>> store
            ? store.Context
            : null;

    /// <summary>
    /// Deletes the identity row after clearing the rows whose restricted foreign keys point at
    /// the user. Organization/group/team memberships and module capability-grant references use
    /// <see cref="DeleteBehavior.Restrict"/>, so leaving them in place makes the user delete fail
    /// with a 23503 foreign-key violation (this is what kept expired demo accounts alive).
    /// </summary>
    /// <param name="db">The context the identity user store is bound to.</param>
    /// <param name="user">The tracked user instance to delete.</param>
    /// <param name="userId">The id of the user being deleted.</param>
    /// <returns>The identity result of the delete.</returns>
    private async Task<IdentityResult> DeleteWithRestrictedReferenceCleanupAsync(
        CoreDbContext db,
        ApplicationUser user,
        Guid userId)
    {
        // The core database context is configured with a retrying execution strategy, which
        // rejects user-initiated transactions unless the whole unit of work runs through
        // CreateExecutionStrategy().ExecuteAsync(...).
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            // A single transaction keeps the cleanup and the identity delete together: if the
            // delete still fails (some other constraint), the memberships come back instead of
            // being silently stripped from a user that still exists. The in-memory provider used
            // by unit tests does not support transactions, so only relational providers get one.
            IDbContextTransaction? transaction = null;
            if (db.Database.IsRelational())
            {
                transaction = await db.Database.BeginTransactionAsync();
            }

            try
            {
                await RemoveRestrictedUserReferencesAsync(db, userId);

                var result = await _userManager.DeleteAsync(user);
                if (!result.Succeeded)
                {
                    if (transaction is not null)
                    {
                        await transaction.RollbackAsync();
                    }

                    return result;
                }

                if (transaction is not null)
                {
                    await transaction.CommitAsync();
                }

                return result;
            }
            finally
            {
                if (transaction is not null)
                {
                    await transaction.DisposeAsync();
                }
            }
        });
    }

    /// <summary>
    /// Removes the rows that hold a restricted foreign key onto the user row.
    /// </summary>
    /// <param name="db">The scoped core database context.</param>
    /// <param name="userId">The id of the user being deleted.</param>
    private static async Task RemoveRestrictedUserReferencesAsync(CoreDbContext db, Guid userId)
    {
        // IgnoreQueryFilters: a membership of a soft-deleted organization, group or team is
        // hidden from normal queries but still holds the restricted constraint.
        var organizationMemberships = await db.OrganizationMembers
            .IgnoreQueryFilters()
            .Where(m => m.UserId == userId)
            .ToListAsync();
        var groupMemberships = await db.GroupMembers
            .IgnoreQueryFilters()
            .Where(m => m.UserId == userId)
            .ToListAsync();
        var teamMemberships = await db.TeamMembers
            .IgnoreQueryFilters()
            .Where(m => m.UserId == userId)
            .ToListAsync();

        // Capability grants keep their audit trail; only the reference to the deleted
        // administrator is cleared (both columns are optional, but the FK is Restrict).
        var grants = await db.ModuleCapabilityGrants
            .Where(g => g.GrantedByUserId == userId || g.RejectedByUserId == userId)
            .ToListAsync();

        if (organizationMemberships.Count == 0 && groupMemberships.Count == 0 &&
            teamMemberships.Count == 0 && grants.Count == 0)
        {
            return;
        }

        if (organizationMemberships.Count > 0)
        {
            db.OrganizationMembers.RemoveRange(organizationMemberships);
        }

        if (groupMemberships.Count > 0)
        {
            db.GroupMembers.RemoveRange(groupMemberships);
        }

        if (teamMemberships.Count > 0)
        {
            db.TeamMembers.RemoveRange(teamMemberships);
        }

        foreach (var grant in grants)
        {
            if (grant.GrantedByUserId == userId)
            {
                grant.GrantedByUserId = null;
            }

            if (grant.RejectedByUserId == userId)
            {
                grant.RejectedByUserId = null;
            }
        }

        if (grants.Count > 0)
        {
            db.ModuleCapabilityGrants.UpdateRange(grants);
        }

        await db.SaveChangesAsync();
    }

    /// <inheritdoc/>
    public async Task<bool> DisableUserAsync(Guid userId)
    {
        var user = await _userManager.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            return false;
        }

        user.IsActive = false;
        var result = await _userManager.UpdateAsync(user);
        if (!result.Succeeded)
        {
            return false;
        }

        // Disabling is the primary containment step after a credential compromise: every token
        // and cookie session issued before this point must stop working now.
        await _credentialInvalidator.InvalidateAsync(userId, "account disabled");

        _logger.LogInformation("User {UserId} disabled", userId);
        return true;
    }

    /// <inheritdoc/>
    public async Task<bool> EnableUserAsync(Guid userId)
    {
        var user = await _userManager.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            return false;
        }

        user.IsActive = true;
        var result = await _userManager.UpdateAsync(user);
        if (!result.Succeeded)
        {
            return false;
        }

        _logger.LogInformation("User {UserId} enabled", userId);
        return true;
    }

    /// <inheritdoc/>
    public async Task<bool> AdminResetPasswordAsync(Guid userId, AdminResetPasswordRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var user = await _userManager.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            return false;
        }

        var token = await _userManager.GeneratePasswordResetTokenAsync(user);
        var result = await _userManager.ResetPasswordAsync(user, token, request.NewPassword);
        if (!result.Succeeded)
        {
            var errors = string.Join(", ", result.Errors.Select(e => $"{e.Code}: {e.Description}"));
            _logger.LogWarning("Admin password reset failed for user {UserId}: {Errors}", userId, errors);
            return false;
        }

        _logger.LogInformation("Admin reset password for user {UserId}", userId);

        // A password reset is a recovery action: anything the previous password could still do
        // must stop.
        await _credentialInvalidator.InvalidateAsync(userId, "admin password reset");

        return true;
    }

    private static UserDto MapToDto(ApplicationUser user, IList<string> roles)
    {
        return new UserDto
        {
            Id = user.Id,
            Username = user.UserName!,
            Email = user.Email,
            DisplayName = user.DisplayName,
            AvatarUrl = user.AvatarUrl,
            Locale = user.Locale,
            Timezone = user.Timezone,
            IsActive = user.IsActive,
            EmailConfirmed = user.EmailConfirmed,
            CreatedAt = user.CreatedAt,
            LastLoginAt = user.LastLoginAt,
            IsDemoUser = user.IsDemoUser,
            DemoExpiresAt = user.IsDemoUser ? user.CreatedAt.Add(DemoAccountPolicy.AccountLifetime) : null,
            Roles = roles.ToList(),
        };
    }
}
