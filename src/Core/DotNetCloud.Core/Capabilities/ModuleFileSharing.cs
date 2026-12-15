namespace DotNetCloud.Core.Capabilities;

/// <summary>
/// The kind of principal a module-owned Files node is shared with.
/// </summary>
public enum ModuleFileShareType
{
    /// <summary>Shared with one user.</summary>
    User = 0,

    /// <summary>Shared with a team.</summary>
    Team = 1,

    /// <summary>Shared with a group.</summary>
    Group = 2,
}

/// <summary>
/// Permission level granted by a module-created Files share.
/// </summary>
public enum ModuleFileSharePermission
{
    /// <summary>Read-only access.</summary>
    Read = 0,

    /// <summary>Read and write access.</summary>
    ReadWrite = 1,

    /// <summary>Full access, including delete and re-share.</summary>
    Full = 2,
}

/// <summary>
/// One Files share row created or updated by a module on a module-owned node.
/// </summary>
public sealed record ModuleFileShareInfo
{
    /// <summary>Gets the share id.</summary>
    public required Guid ShareId { get; init; }

    /// <summary>Gets the module-owned file node id.</summary>
    public required Guid NodeId { get; init; }

    /// <summary>Gets the share target kind.</summary>
    public required ModuleFileShareType ShareType { get; init; }

    /// <summary>Gets the target user, team or group id.</summary>
    public required Guid SharedWithId { get; init; }

    /// <summary>Gets the permission granted by the share.</summary>
    public required ModuleFileSharePermission Permission { get; init; }

    /// <summary>Gets the optional expiry (UTC), or <see langword="null"/> for none.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>Gets when the share was created (UTC).</summary>
    public DateTimeOffset CreatedAt { get; init; }
}
