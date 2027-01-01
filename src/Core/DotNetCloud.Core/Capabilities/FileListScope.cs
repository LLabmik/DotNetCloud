namespace DotNetCloud.Core.Capabilities;

/// <summary>
/// Selects which part of the acting user's Files tree a module-facing listing covers.
/// </summary>
/// <remarks>
/// Visibility is always resolved by the Files module through its permission service
/// (<c>IPermissionService.GetEffectivePermissionAsync</c>): owner or ancestor-owner, direct user
/// share, team share, group share and folder inheritance all count, and expired shares do not.
/// </remarks>
public enum FileListScope
{
    /// <summary>
    /// Only nodes owned by the acting user (the default; the original owner-only behaviour).
    /// </summary>
    Own = 0,

    /// <summary>
    /// Only nodes shared with the acting user (not owned by them): direct user shares, team/group
    /// shares and folder-inherited shares, excluding expired shares.
    /// </summary>
    Shared = 1,

    /// <summary>
    /// Everything the acting user can reach: own nodes plus nodes shared with them.
    /// </summary>
    Visible = 2,
}
