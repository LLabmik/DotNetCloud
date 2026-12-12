namespace DotNetCloud.Core.Modules;

/// <summary>
/// Module IDs that ship with the product (built from this repository).
/// </summary>
/// <remarks>
/// Only these IDs may have the capabilities declared in their own manifest granted automatically at
/// discovery time. Anything else — including a directory that appeared in <c>modules/</c> without an
/// installer record — is treated as an untrusted package and its capability requests are written as
/// <c>Pending</c> until an administrator approves them. Without that anchor a process running as the
/// service account could drop a folder plus a manifest into <c>modules/</c> and self-authorize
/// privileged capabilities on the next restart.
/// </remarks>
public static class BundledModules
{
    /// <summary>
    /// The set of module IDs shipped with the product. Comparison is case-insensitive.
    /// </summary>
    public static readonly IReadOnlySet<string> ModuleIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "dotnetcloud.about",
        "dotnetcloud.ai",
        "dotnetcloud.bookmarks",
        "dotnetcloud.calendar",
        "dotnetcloud.chat",
        "dotnetcloud.contacts",
        "dotnetcloud.email",
        "dotnetcloud.example",
        "dotnetcloud.files",
        "dotnetcloud.music",
        "dotnetcloud.notes",
        "dotnetcloud.photos",
        "dotnetcloud.tracks",
        "dotnetcloud.video",
    };

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="moduleId"/> identifies a product-shipped
    /// module. Accepts both fully-qualified ("dotnetcloud.files") and short ("files") forms.
    /// </summary>
    /// <param name="moduleId">The module id to test.</param>
    public static bool IsBundled(string moduleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        var shortName = moduleId.StartsWith("dotnetcloud.", StringComparison.OrdinalIgnoreCase)
            ? moduleId["dotnetcloud.".Length..]
            : moduleId;
        return ModuleIds.Contains("dotnetcloud." + shortName);
    }
}
