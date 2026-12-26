namespace DotNetCloud.Core.Capabilities;

/// <summary>
/// The file-listing scopes a module may request through <see cref="IFileDirectory"/> and the
/// canonical module API.
/// </summary>
public static class FileListScopes
{
    /// <summary>Only nodes owned by the acting user.</summary>
    public const string Own = "own";

    /// <summary>Nodes shared with the acting user by another owner (user, team and group shares).</summary>
    public const string Shared = "shared";

    /// <summary>Own nodes plus nodes shared with the acting user.</summary>
    public const string Visible = "visible";

    /// <summary>
    /// Normalizes a caller-supplied scope. A missing scope means <see cref="Own"/>; anything
    /// outside the allowlist is rejected rather than widening visibility.
    /// </summary>
    /// <param name="scope">The requested scope.</param>
    /// <param name="normalized">The canonical lower-case scope.</param>
    /// <returns><see langword="true"/> when the scope is valid; otherwise <see langword="false"/>.</returns>
    public static bool TryNormalize(string? scope, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(scope))
        {
            normalized = Own;
            return true;
        }

        switch (scope.Trim().ToLowerInvariant())
        {
            case Own:
                normalized = Own;
                return true;

            case Shared:
                normalized = Shared;
                return true;

            case Visible:
                normalized = Visible;
                return true;

            default:
                normalized = Own;
                return false;
        }
    }
}
