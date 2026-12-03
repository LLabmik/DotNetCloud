using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Organizations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Auth.Services;

/// <summary>
/// Keeps the organization-membership table converged with the identity store.
/// </summary>
/// <remarks>
/// <para>
/// Organization membership is what makes the built-in "All Users" group resolve for a user.
/// Admin shared-folder grants (for example the media-library "Movies"/"TV" sources) are attached
/// to that group, so an account that exists in the identity store but has no
/// <c>OrganizationMember</c> row is denied every shared folder. The Files module fails closed in
/// that case, and the Video/Music stream and download endpoints answer <c>404</c>.
/// </para>
/// <para>
/// <see cref="AuthService.RegisterAsync"/> calls
/// <see cref="EnsureDefaultOrganizationMembershipAsync"/> for every new account, and the start-up
/// convergence step in <c>Program.InitializeDatabaseAsync</c> calls
/// <see cref="BackfillActiveUsersAsync"/> so accounts created before this existed are repaired on
/// the next restart.
/// </para>
/// </remarks>
public interface IOrganizationMembershipProvisioner
{
    /// <summary>
    /// Adds the user to the default organization when they are not a member of it yet.
    /// </summary>
    /// <param name="userId">Identity user id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when a membership row was created; otherwise <see langword="false"/>.</returns>
    Task<bool> EnsureDefaultOrganizationMembershipAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds every active identity user that is missing from the default organization.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of membership rows created.</returns>
    Task<int> BackfillActiveUsersAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Default <see cref="IOrganizationMembershipProvisioner"/> backed by <see cref="CoreDbContext"/>.
/// </summary>
/// <remarks>
/// Each operation runs on its own short-lived context from <see cref="IDbContextFactory"/> so the
/// provisioner can be resolved from a long-lived scope (registration request, start-up sweep)
/// without capturing a shared context.
/// </remarks>
public sealed class OrganizationMembershipProvisioner : IOrganizationMembershipProvisioner
{
    private readonly IDbContextFactory _dbContextFactory;
    private readonly ILogger<OrganizationMembershipProvisioner> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="OrganizationMembershipProvisioner"/> class.
    /// </summary>
    /// <param name="dbContextFactory">Factory used to create a short-lived context per operation.</param>
    /// <param name="logger">The logger.</param>
    public OrganizationMembershipProvisioner(
        IDbContextFactory dbContextFactory,
        ILogger<OrganizationMembershipProvisioner> logger)
    {
        _dbContextFactory = dbContextFactory;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<bool> EnsureDefaultOrganizationMembershipAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty)
            return false;

        await using var dbContext = _dbContextFactory.CreateDbContext();

        var organizationId = await ResolveDefaultOrganizationIdAsync(dbContext, cancellationToken);
        if (organizationId == Guid.Empty)
        {
            _logger.LogDebug(
                "No organization exists; skipping default membership for user {UserId}.", userId);
            return false;
        }

        return await EnsureMembershipAsync(dbContext, organizationId, userId, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<int> BackfillActiveUsersAsync(CancellationToken cancellationToken = default)
    {
        await using var dbContext = _dbContextFactory.CreateDbContext();

        var organizationId = await ResolveDefaultOrganizationIdAsync(dbContext, cancellationToken);
        if (organizationId == Guid.Empty)
            return 0;

        var activeUserIds = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.IsActive)
            .Select(u => u.Id)
            .ToListAsync(cancellationToken);

        if (activeUserIds.Count == 0)
            return 0;

        // Include inactive memberships: an administrator who deliberately deactivated a
        // membership must not have it silently reactivated by a convergence sweep.
        var memberIds = await dbContext.OrganizationMembers
            .AsNoTracking()
            .Where(m => m.OrganizationId == organizationId)
            .Select(m => m.UserId)
            .ToListAsync(cancellationToken);

        var memberSet = memberIds.ToHashSet();
        var missingUserIds = activeUserIds.Where(id => !memberSet.Contains(id)).ToList();
        if (missingUserIds.Count == 0)
            return 0;

        var joinedAt = DateTime.UtcNow;
        foreach (var userId in missingUserIds)
        {
            dbContext.OrganizationMembers.Add(new OrganizationMember
            {
                OrganizationId = organizationId,
                UserId = userId,
                JoinedAt = joinedAt,
                IsActive = true,
                RoleIds = new List<Guid> { OrgRoleIds.OrgMember },
            });
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Organization membership backfill: added {Count} active user(s) to organization {OrganizationId}.",
            missingUserIds.Count, organizationId);

        return missingUserIds.Count;
    }

    private async Task<bool> EnsureMembershipAsync(
        CoreDbContext dbContext,
        Guid organizationId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var alreadyMember = await dbContext.OrganizationMembers
            .AnyAsync(m => m.OrganizationId == organizationId && m.UserId == userId, cancellationToken);

        if (alreadyMember)
            return false;

        dbContext.OrganizationMembers.Add(new OrganizationMember
        {
            OrganizationId = organizationId,
            UserId = userId,
            JoinedAt = DateTime.UtcNow,
            IsActive = true,
            RoleIds = new List<Guid> { OrgRoleIds.OrgMember },
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "User {UserId} joined the default organization {OrganizationId}.",
            userId, organizationId);

        return true;
    }

    /// <summary>
    /// Resolves the default organization the same way <c>GroupDirectoryService</c> does:
    /// the oldest non-deleted organization.
    /// </summary>
    private static async Task<Guid> ResolveDefaultOrganizationIdAsync(
        CoreDbContext dbContext,
        CancellationToken cancellationToken)
    {
        return await dbContext.Organizations
            .AsNoTracking()
            .Where(o => !o.IsDeleted)
            .OrderBy(o => o.CreatedAt)
            .Select(o => o.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }
}
