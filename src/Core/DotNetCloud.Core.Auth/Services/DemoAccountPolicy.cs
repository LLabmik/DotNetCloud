using System.Globalization;
using DotNetCloud.Core.Constants;
using DotNetCloud.Core.Data.Entities.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace DotNetCloud.Core.Auth.Services;

/// <summary>
/// Thrown when a demo account cannot be created because the configured limit of enabled,
/// unexpired demo accounts has been reached.
/// </summary>
/// <remarks>
/// Derives directly from <see cref="Exception"/> instead of <see cref="InvalidOperationException"/>
/// so a generic "registration failed" catch cannot swallow the capacity refusal and replace the
/// friendly message with a generic error. Callers that want to surface the refusal must catch
/// this type explicitly.
/// </remarks>
public sealed class DemoAccountLimitReachedException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DemoAccountLimitReachedException"/> class.
    /// </summary>
    /// <param name="message">The user-facing explanation shown on the registration form.</param>
    public DemoAccountLimitReachedException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Capacity snapshot returned by <see cref="DemoAccountPolicy.CheckCapacityAsync"/>.
/// </summary>
/// <param name="CanCreate">Whether a new demo account may be created right now.</param>
/// <param name="ActiveAccounts">Number of enabled, unexpired demo accounts currently in use.</param>
/// <param name="NextSlotAvailableAtUtc">When the next demo slot frees up (only set when at capacity).</param>
public sealed record DemoAccountCapacity(
    bool CanCreate,
    int ActiveAccounts,
    DateTime? NextSlotAvailableAtUtc);

/// <summary>
/// Capacity and lifetime rules for self-registered demo (trial) accounts.
/// </summary>
/// <remarks>
/// Demo accounts are limited to <see cref="DefaultMaxActiveAccounts"/> enabled, unexpired
/// accounts at the same time. The limit is administrator-configurable through the
/// <c>DemoMaxActiveAccounts</c> system setting (Admin → Settings). Once every slot is taken,
/// registration waits until one of the existing demo accounts expires (5 days after creation,
/// when it is removed by the demo cleanup service).
/// </remarks>
public static class DemoAccountPolicy
{
    /// <summary>
    /// Fallback limit used when the <c>DemoMaxActiveAccounts</c> setting is absent or unreadable.
    /// Mirrors the seeded default in <see cref="SystemSettingKeys.DemoMaxActiveAccountsDefault"/>.
    /// </summary>
    public const int DefaultMaxActiveAccounts = 50;

    /// <summary>
    /// Lowest allowed administrator-configured limit.
    /// </summary>
    public const int MinMaxActiveAccounts = SystemSettingKeys.DemoMaxActiveAccountsMin;

    /// <summary>
    /// Highest allowed administrator-configured limit.
    /// </summary>
    public const int MaxMaxActiveAccounts = SystemSettingKeys.DemoMaxActiveAccountsMax;

    /// <summary>
    /// How long a demo account remains active before it expires and is deleted.
    /// </summary>
    public static readonly TimeSpan AccountLifetime = TimeSpan.FromDays(5);

    // Serializes the capacity check with the account creation that follows it, so a burst of
    // parallel sign-ups cannot overshoot the configured limit.
    //
    // This gate is deliberately process-local: the core runs as one supervisor process, so this
    // covers every registration path (REST API and the Blazor registration form). If the core is
    // ever run as more than one instance, this must become a database-level lock (transaction
    // with a serializable range, or an advisory lock) instead.
    private static readonly SemaphoreSlim RegistrationGate = new(1, 1);

    // Upper bound on how long a registration may wait for the gate. A create that somehow wedges
    // must not block every later demo sign-up; after this wait the caller proceeds with an
    // unlocked capacity check, so the overshoot window is at most a single in-flight create.
    private static readonly TimeSpan RegistrationGateTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Resolves the raw <c>DemoMaxActiveAccounts</c> setting into a usable limit.
    /// </summary>
    /// <param name="rawValue">The raw string value from the system setting, or <c>null</c> when absent.</param>
    /// <returns>
    /// The configured limit clamped to
    /// <see cref="MinMaxActiveAccounts"/>–<see cref="MaxMaxActiveAccounts"/>, or
    /// <see cref="DefaultMaxActiveAccounts"/> when the value is absent or not a number.
    /// </returns>
    public static int ResolveMaxActiveAccounts(string? rawValue)
    {
        if (!int.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            return DefaultMaxActiveAccounts;
        }

        return Math.Clamp(value, MinMaxActiveAccounts, MaxMaxActiveAccounts);
    }

    /// <summary>
    /// Counts the demo accounts that are still enabled and not yet expired at
    /// <paramref name="utcNow"/>. Expired or disabled demo accounts do not occupy a slot.
    /// </summary>
    /// <param name="users">The users queryable (for example <c>UserManager.Users</c>).</param>
    /// <param name="utcNow">The current UTC time.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of active demo accounts.</returns>
    public static Task<int> CountActiveAccountsAsync(
        IQueryable<ApplicationUser> users,
        DateTime utcNow,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(users);

        return ActiveAccounts(users, utcNow - AccountLifetime).CountAsync(cancellationToken);
    }

    /// <summary>
    /// Checks whether another demo account can be created at <paramref name="utcNow"/>.
    /// </summary>
    /// <param name="users">The users queryable (for example <c>UserManager.Users</c>).</param>
    /// <param name="maxActiveAccounts">The configured limit of active demo accounts.</param>
    /// <param name="utcNow">The current UTC time.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The capacity snapshot, including when the next spot frees up if full.</returns>
    public static async Task<DemoAccountCapacity> CheckCapacityAsync(
        IQueryable<ApplicationUser> users,
        int maxActiveAccounts,
        DateTime utcNow,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(users);

        var active = ActiveAccounts(users, utcNow - AccountLifetime);
        var activeCount = await active.CountAsync(cancellationToken);
        if (activeCount < maxActiveAccounts)
        {
            return new DemoAccountCapacity(true, activeCount, null);
        }

        var oldestCreatedAt = await active
            .Select(u => (DateTime?)u.CreatedAt)
            .MinAsync(cancellationToken);

        return new DemoAccountCapacity(
            false,
            activeCount,
            oldestCreatedAt is { } oldest ? oldest + AccountLifetime : utcNow);
    }

    /// <summary>
    /// Builds the friendly message shown to somebody trying to register when every demo slot is taken.
    /// </summary>
    /// <param name="maxActiveAccounts">The configured limit of active demo accounts.</param>
    /// <param name="nextSlotAvailableAtUtc">When the next slot is expected to free up, if known.</param>
    /// <returns>The user-facing message.</returns>
    public static string BuildLimitReachedMessage(
        int maxActiveAccounts,
        DateTime? nextSlotAvailableAtUtc)
    {
        var nextSlotText = nextSlotAvailableAtUtc is { } next
            ? $" The next spot opens up around {next.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC."
            : string.Empty;

        return $"Thanks for your interest! All {maxActiveAccounts} demo spots are currently in use.{nextSlotText} " +
               "Demo accounts are automatically deleted 5 days after they are created, so please try again then.";
    }

    /// <summary>
    /// Creates a demo account, enforcing the active demo account limit atomically with the creation
    /// so concurrent sign-ups cannot exceed it.
    /// </summary>
    /// <param name="users">The users queryable (for example <c>UserManager.Users</c>).</param>
    /// <param name="userManager">The identity user manager used to create the account.</param>
    /// <param name="user">The demo user to create.</param>
    /// <param name="password">The requested password.</param>
    /// <param name="maxActiveAccounts">The configured limit of active demo accounts.</param>
    /// <param name="utcNow">The current UTC time.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The identity result of the creation.</returns>
    /// <exception cref="DemoAccountLimitReachedException">
    /// Thrown when the configured number of active demo accounts has been reached.
    /// </exception>
    public static async Task<IdentityResult> CreateAccountAsync(
        IQueryable<ApplicationUser> users,
        UserManager<ApplicationUser> userManager,
        ApplicationUser user,
        string password,
        int maxActiveAccounts,
        DateTime utcNow,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(userManager);
        ArgumentNullException.ThrowIfNull(user);

        var acquired = await RegistrationGate.WaitAsync(RegistrationGateTimeout, cancellationToken);
        try
        {
            var capacity = await CheckCapacityAsync(users, maxActiveAccounts, utcNow, cancellationToken);
            if (!capacity.CanCreate)
            {
                throw new DemoAccountLimitReachedException(
                    BuildLimitReachedMessage(maxActiveAccounts, capacity.NextSlotAvailableAtUtc));
            }

            return await userManager.CreateAsync(user, password);
        }
        finally
        {
            if (acquired)
            {
                RegistrationGate.Release();
            }
        }
    }

    private static IQueryable<ApplicationUser> ActiveAccounts(IQueryable<ApplicationUser> users, DateTime cutoff)
        => users.Where(u => u.IsDemoUser && u.IsActive && u.CreatedAt > cutoff);
}
