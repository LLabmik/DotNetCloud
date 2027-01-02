namespace DotNetCloud.Core.Events;

/// <summary>
/// Raised when a user account is permanently deleted from the system.
/// Subscribers should clean up all data associated with the deleted user.
/// </summary>
/// <remarks>
/// Published by <c>UserManagementService.DeleteUserAsync</c> after the user
/// record is successfully removed from the identity store.
/// </remarks>
public sealed record UserDeletedEvent : IEvent
{
    /// <inheritdoc />
    public required Guid EventId { get; init; }

    /// <inheritdoc />
    public required DateTime CreatedAt { get; init; }

    /// <summary>
    /// The ID of the deleted user.
    /// </summary>
    public required Guid UserId { get; init; }

    /// <summary>
    /// The login name of the deleted user, when known (captured before the identity row is removed).
    /// </summary>
    public string? UserName { get; init; }

    /// <summary>
    /// When the user was deleted (UTC).
    /// </summary>
    public required DateTime DeletedAt { get; init; }

    /// <summary>
    /// The ID of the administrator who deleted the account, when the deletion was user-initiated.
    /// <see langword="null"/> for automated cleanup (e.g. expired demo accounts).
    /// </summary>
    public Guid? DeletedByUserId { get; init; }

    /// <summary>
    /// The login name of the administrator who deleted the account, when known.
    /// </summary>
    public string? DeletedByUserName { get; init; }
}
