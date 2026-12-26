using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.DTOs.Search;

namespace DotNetCloud.Core.Services.ModuleApis;

/// <summary>
/// Why a Files-module operation produced no content.
/// </summary>
/// <remarks>
/// The distinction matters to callers: <see cref="NotFound"/> means the user does not own that node
/// (or it was deleted), while <see cref="Unavailable"/> means the Files module is not running. A UI
/// should say "that file is gone" in the first case and "file access is temporarily unavailable" in
/// the second, and a caller must not treat either one as an empty document.
/// </remarks>
public enum FilesAccessStatus
{
    /// <summary>The operation succeeded.</summary>
    Success,

    /// <summary>The node does not exist, was deleted, or is not the user's.</summary>
    NotFound,

    /// <summary>The Files module is not installed, not running, or refused the call.</summary>
    Unavailable,

    /// <summary>The Files module reported an error.</summary>
    Failed,
}

/// <summary>
/// Result of listing one folder of a user's files.
/// </summary>
public sealed record FileListResult
{
    /// <summary>Gets the outcome of the call.</summary>
    public required FilesAccessStatus Status { get; init; }

    /// <summary>Gets the folder's children, folders first, as the Files module ordered them.</summary>
    public IReadOnlyList<FileNodeInfo> Nodes { get; init; } = [];

    /// <summary>Gets the total number of children in the folder, before paging.</summary>
    public int TotalCount { get; init; }

    /// <summary>Gets the module's error message, when it reported one.</summary>
    public string? ErrorMessage { get; init; }
}

/// <summary>
/// Result of opening one file's current content.
/// </summary>
public sealed record FileReadResult
{
    /// <summary>Gets the outcome of the call.</summary>
    public required FilesAccessStatus Status { get; init; }

    /// <summary>
    /// Gets the content, positioned at the start, when <see cref="Status"/> is
    /// <see cref="FilesAccessStatus.Success"/>. The caller owns and must dispose it.
    /// </summary>
    public Stream? Content { get; init; }

    /// <summary>Gets the module's error message, when it reported one.</summary>
    public string? ErrorMessage { get; init; }
}

/// <summary>
/// Result of storing a file in a user's Files tree.
/// </summary>
public sealed record FileWriteResult
{
    /// <summary>Gets the outcome of the call.</summary>
    public required FilesAccessStatus Status { get; init; }

    /// <summary>Gets the created (or newly versioned) node.</summary>
    public FileNodeInfo? Node { get; init; }

    /// <summary>Gets the module's error message, when it reported one.</summary>
    public string? ErrorMessage { get; init; }
}

/// <summary>
/// Result of resolving one node in a user's Files tree.
/// </summary>
public sealed record FileNodeResult
{
    /// <summary>Gets the outcome of the call.</summary>
    public required FilesAccessStatus Status { get; init; }

    /// <summary>Gets the node metadata, when <see cref="Status"/> is <see cref="FilesAccessStatus.Success"/>.</summary>
    public FileNodeInfo? Node { get; init; }

    /// <summary>Gets the module's error message, when it reported one.</summary>
    public string? ErrorMessage { get; init; }
}

/// <summary>
/// Result of creating or updating a module-owned Files share.
/// </summary>
public sealed record FileShareResult
{
    /// <summary>Gets the outcome of the call.</summary>
    public required FilesAccessStatus Status { get; init; }

    /// <summary>Gets the created or updated share.</summary>
    public ModuleFileShareInfo? Share { get; init; }

    /// <summary>Gets the module's error message, when it reported one.</summary>
    public string? ErrorMessage { get; init; }
}

/// <summary>
/// Result of removing matching module-owned Files shares.
/// </summary>
public sealed record FileShareDeleteResult
{
    /// <summary>Gets the outcome of the call.</summary>
    public required FilesAccessStatus Status { get; init; }

    /// <summary>Gets how many share rows were removed.</summary>
    public int Removed { get; init; }

    /// <summary>Gets the module's error message, when it reported one.</summary>
    public string? ErrorMessage { get; init; }
}

/// <summary>
/// Result of moving one node of a user's Files tree to that user's trash.
/// </summary>
public sealed record FileDeleteResult
{
    /// <summary>Gets the outcome of the call.</summary>
    public required FilesAccessStatus Status { get; init; }

    /// <summary>Gets the module's error message, when it reported one.</summary>
    public string? ErrorMessage { get; init; }
}

/// <summary>
/// Result of extracting bounded text from a document file.
/// </summary>
public sealed record FileExtractionResult
{
    /// <summary>Gets the outcome of the call.</summary>
    public required FilesAccessStatus Status { get; init; }

    /// <summary>Gets whether extraction produced text.</summary>
    public bool Success { get; init; }

    /// <summary>Gets a caller-safe error message when the call did not produce text.</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>Gets the requested text slice.</summary>
    public string Text { get; init; } = string.Empty;

    /// <summary>Gets the total number of characters in the extracted document text.</summary>
    public int TotalChars { get; init; }

    /// <summary>Gets whether more text follows the returned slice.</summary>
    public bool Truncated { get; init; }

    /// <summary>Gets the MIME type used for extraction.</summary>
    public string MimeType { get; init; } = string.Empty;

    /// <summary>Gets extractor metadata (page count, sheet count, author, title, ...).</summary>
    public IReadOnlyDictionary<string, string> Metadata { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// Result of reading a bounded range from a spreadsheet.
/// </summary>
public sealed record FileSheetResult
{
    /// <summary>Gets the outcome of the call.</summary>
    public required FilesAccessStatus Status { get; init; }

    /// <summary>Gets whether extraction produced sheet information.</summary>
    public bool Success { get; init; }

    /// <summary>Gets a caller-safe error message when the call did not produce sheet information.</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>Gets all sheet names in the workbook.</summary>
    public IReadOnlyList<string> SheetNames { get; init; } = [];

    /// <summary>Gets the sheet the rows were read from, or <see langword="null"/> for a names-only request.</summary>
    public string? SheetName { get; init; }

    /// <summary>Gets the returned rows.</summary>
    public IReadOnlyList<ExtractedSheetRow> Rows { get; init; } = [];

    /// <summary>Gets the highest populated row number in the sheet.</summary>
    public int TotalRows { get; init; }

    /// <summary>Gets the MIME type used for extraction.</summary>
    public string MimeType { get; init; } = string.Empty;
}

/// <summary>One content-search hit across the acting user's files.</summary>
public sealed record ContentSearchHit
{
    /// <summary>Gets the hit's file node id.</summary>
    public required string NodeId { get; init; }

    /// <summary>Gets the file name.</summary>
    public required string Name { get; init; }

    /// <summary>Gets an optional path hint (the file's materialized path).</summary>
    public string PathHint { get; init; } = string.Empty;

    /// <summary>Gets the snippet around the match.</summary>
    public string Snippet { get; init; } = string.Empty;

    /// <summary>Gets the relevance score.</summary>
    public double Score { get; init; }

    /// <summary>Gets the file's MIME type, when indexed.</summary>
    public string MimeType { get; init; } = string.Empty;
}

/// <summary>
/// Result of a full-text content search restricted to visible files.
/// </summary>
public sealed record ContentSearchResult
{
    /// <summary>Gets the outcome of the call.</summary>
    public required FilesAccessStatus Status { get; init; }

    /// <summary>Gets whether the search ran.</summary>
    public bool Success { get; init; }

    /// <summary>Gets a caller-safe error message when the search could not run.</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>Gets the total number of matching documents.</summary>
    public int Total { get; init; }

    /// <summary>Gets the matching files for the requested page.</summary>
    public IReadOnlyList<ContentSearchHit> Hits { get; init; } = [];
}

/// <summary>
/// One folder offered by the media-library source picker. Unlike <see cref="FileNodeInfo"/> this
/// carries the virtual-node descriptor an admin shared mount needs to become a scan source.
/// </summary>
public sealed record MediaFolderInfo
{
    /// <summary>Gets the folder node id (synthetic for a virtual node).</summary>
    public required Guid Id { get; init; }

    /// <summary>Gets the display name.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Gets the node type; the picker only offers <c>Folder</c>.</summary>
    public string NodeType { get; init; } = "Folder";

    /// <summary>Gets the parent folder id, when the node has one.</summary>
    public Guid? ParentId { get; init; }

    /// <summary>Gets a value indicating whether the node is synthetic.</summary>
    public bool IsVirtual { get; init; }

    /// <summary>Gets the virtual source discriminator (for example <c>AdminSharedFolder</c>).</summary>
    public string? VirtualSourceKind { get; init; }

    /// <summary>Gets the stable source id of a virtual node.</summary>
    public Guid? VirtualSourceId { get; init; }

    /// <summary>Gets the relative path inside a virtual source.</summary>
    public string? VirtualRelativePath { get; init; }

    /// <summary>Gets the Material icon name the Files module suggests.</summary>
    public string? IconName { get; init; }
}

/// <summary>
/// Result of listing one folder for the media-library source picker.
/// </summary>
public sealed record MediaFolderListResult
{
    /// <summary>Gets the outcome of the call.</summary>
    public required FilesAccessStatus Status { get; init; }

    /// <summary>Gets the folders in the requested folder, virtual shared mounts included.</summary>
    public IReadOnlyList<MediaFolderInfo> Folders { get; init; } = [];

    /// <summary>Gets the module's error message, when it reported one.</summary>
    public string? ErrorMessage { get; init; }
}

/// <summary>
/// Result of resolving one folder for the media-library source picker.
/// </summary>
public sealed record MediaFolderResult
{
    /// <summary>Gets the outcome of the call.</summary>
    public required FilesAccessStatus Status { get; init; }

    /// <summary>Gets the folder, when <see cref="Status"/> is <see cref="FilesAccessStatus.Success"/>.</summary>
    public MediaFolderInfo? Folder { get; init; }

    /// <summary>Gets the module's error message, when it reported one.</summary>
    public string? ErrorMessage { get; init; }
}
