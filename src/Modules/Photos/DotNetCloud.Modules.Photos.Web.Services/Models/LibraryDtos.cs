namespace DotNetCloud.Modules.Photos.Web.Services;

using System.Text.Json.Serialization;

/// <summary>One persisted photo-library scan source, as the module host exchanges it.</summary>
/// <param name="SourceKind"><c>OwnedFileNode</c> or <c>SharedMount</c>.</param>
/// <param name="FolderId">Owned folder id; empty for the user's root or a shared mount.</param>
/// <param name="SharedFolderId">Admin shared-folder id for a shared mount.</param>
/// <param name="RelativePath">Path inside an admin shared folder; empty at its root.</param>
/// <param name="DisplayPath">User-facing path captured when the source was picked.</param>
/// <param name="DisplayName">User-facing name.</param>
/// <param name="Enabled">Whether the source participates in scans.</param>
public sealed record LibrarySourceDto(
    string? SourceKind,
    string? FolderId,
    string? SharedFolderId,
    string? RelativePath,
    string? DisplayPath,
    string? DisplayName,
    bool Enabled)
{
    /// <summary>Gets a value indicating whether the source is an admin shared mount.</summary>
    [JsonIgnore]
    public bool IsShared => string.Equals(SourceKind, "SharedMount", StringComparison.OrdinalIgnoreCase);

    /// <summary>Gets a stable identity key used to de-duplicate and remove sources.</summary>
    [JsonIgnore]
    public string Key => IsShared
        ? $"shared:{SharedFolderId}:{RelativePath?.Trim('/')}"
        : $"owned:{FolderId ?? "root"}";
}

/// <summary>One folder offered by the source picker.</summary>
/// <param name="Id">The folder node id.</param>
/// <param name="Name">Display name.</param>
/// <param name="NodeType">Node type; <c>Folder</c> for pickable entries.</param>
/// <param name="IsVirtual">Whether the node is synthetic.</param>
/// <param name="VirtualSourceKind">Virtual source discriminator, for example <c>AdminSharedFolder</c>.</param>
/// <param name="VirtualSourceId">Stable source id of a virtual node.</param>
/// <param name="VirtualRelativePath">Path inside the virtual source.</param>
/// <param name="IconName">Suggested Material icon.</param>
public sealed record LibraryFolderDto(
    string? Id,
    string? Name,
    string? NodeType,
    bool IsVirtual,
    string? VirtualSourceKind,
    string? VirtualSourceId,
    string? VirtualRelativePath,
    string? IconName);

/// <summary>The handle of a started library scan.</summary>
/// <param name="ScanId">The poll handle.</param>
public sealed record LibraryScanStartDto(string? ScanId);

/// <summary>Live and final state of one library scan.</summary>
/// <param name="ScanId">The poll handle.</param>
/// <param name="Running">Whether the scan is still working.</param>
/// <param name="Canceled">Whether it was cancelled.</param>
/// <param name="Failed">Whether it failed.</param>
/// <param name="ErrorMessage">A caller-safe reason when <paramref name="Failed"/> is set.</param>
/// <param name="Phase">Current phase.</param>
/// <param name="CurrentFile">File being indexed, when known.</param>
/// <param name="FilesDiscovered">Files found during discovery.</param>
/// <param name="FilesProcessed">Files processed.</param>
/// <param name="TotalFiles">Files scheduled for indexing.</param>
/// <param name="Imported">Files imported.</param>
/// <param name="FailedCount">Files that failed.</param>
/// <param name="Removed">Items removed because their files are gone.</param>
/// <param name="TotalFound">Total candidates found.</param>
/// <param name="Skipped">Candidates already indexed.</param>
/// <param name="PercentComplete">Progress, 0–100.</param>
public sealed record LibraryScanStatusDto(
    string? ScanId,
    bool Running,
    bool Canceled,
    bool Failed,
    string? ErrorMessage,
    string? Phase,
    string? CurrentFile,
    int FilesDiscovered,
    int FilesProcessed,
    int TotalFiles,
    int Imported,
    int FailedCount,
    int Removed,
    int TotalFound,
    int Skipped,
    int PercentComplete)
{
    /// <summary>Gets the scan's final or live one-line summary.</summary>
    [JsonIgnore]
    public string Summary => Failed
        ? ErrorMessage ?? "The scan failed."
        : Canceled
            ? "Scan cancelled."
            : Running
                ? $"{Phase}… {PercentComplete}%"
                : $"Found {TotalFound} · Imported {Imported} · Skipped {Skipped}" +
                  (Removed > 0 ? $" · Removed {Removed}" : string.Empty) +
                  (FailedCount > 0 ? $" · Failed {FailedCount}" : string.Empty);
}

/// <summary>The result of counting items that a source removal would orphan.</summary>
/// <param name="Count">The number of indexed items that would become unreachable.</param>
public sealed record LibraryCountDto(int Count);

/// <summary>The result of pruning orphaned items after a source removal.</summary>
/// <param name="Removed">The number of items removed from the library.</param>
public sealed record LibraryPruneDto(int Removed);
