using DotNetCloud.Core.Capabilities;

namespace DotNetCloud.Modules.Sdk.Api;

/// <summary>A minimal user profile returned by the core.</summary>
/// <param name="Id">The user id.</param>
/// <param name="DisplayName">The display name.</param>
/// <param name="AvatarUrl">The avatar URL, when available.</param>
/// <param name="IsActive">Whether the account is active.</param>
/// <param name="Email">The email address; withheld unless the user consented to it.</param>
public sealed record DncModuleUser(
    string Id,
    string DisplayName,
    string AvatarUrl,
    bool IsActive,
    string Email);

/// <summary>A team the acting user belongs to, as the core reports it.</summary>
/// <param name="Id">The team id.</param>
/// <param name="OrganizationId">The organization the team belongs to.</param>
/// <param name="Name">The team name.</param>
/// <param name="Description">Optional description; empty when unset.</param>
/// <param name="MemberCount">Number of members.</param>
/// <param name="CreatedAt">RFC 3339 timestamp of creation.</param>
public sealed record DncTeam(
    string Id,
    string OrganizationId,
    string Name,
    string Description,
    int MemberCount,
    string CreatedAt);

/// <summary>The end user a module call is acting for.</summary>
/// <param name="UserId">The user id; empty when the module is acting for itself.</param>
/// <param name="DisplayName">The display name.</param>
/// <param name="Email">The email address, when available.</param>
/// <param name="Locale">The user's locale.</param>
/// <param name="Timezone">The user's timezone.</param>
/// <param name="Roles">The user's roles, resolved by the core.</param>
public sealed record DncCurrentUser(
    string UserId,
    string DisplayName,
    string Email,
    string Locale,
    string Timezone,
    IReadOnlyList<string> Roles);

/// <summary>A notification a module asks the core to deliver.</summary>
/// <param name="Title">Title (bounded by the core).</param>
/// <param name="Body">Optional body.</param>
/// <param name="Category">Optional category, for example <c>Reminder</c>.</param>
/// <param name="Link">Optional site-relative action link.</param>
/// <param name="RecipientUserIds">Recipients.</param>
public sealed record DncNotification(
    string Title,
    string? Body,
    string? Category,
    string? Link,
    IReadOnlyList<string> RecipientUserIds);

/// <summary>One entry in the acting user's file list.</summary>
/// <param name="Id">The node id.</param>
/// <param name="Name">Display name.</param>
/// <param name="NodeType"><c>File</c>, <c>Folder</c> or <c>SymbolicLink</c>.</param>
/// <param name="MimeType">MIME type; empty for folders.</param>
/// <param name="Size">Size in bytes; 0 for folders.</param>
/// <param name="ParentId">Parent folder id; empty at the root of the user's files.</param>
/// <param name="UpdatedAt">RFC 3339 timestamp of the last content change; empty when unknown.</param>
public sealed record DncFileNode(
    string Id,
    string Name,
    string NodeType,
    string MimeType,
    long Size,
    string ParentId,
    string UpdatedAt)
{
    /// <summary>Owning module id for a module-owned node; null for ordinary files.</summary>
    public string? ModuleId { get; init; }

    /// <summary>Owning module's external record id for a module-owned node.</summary>
    public string? ExternalId { get; init; }
}

/// <summary>One Files share row created by a module on a module-owned node.</summary>
/// <param name="ShareId">The Files share id.</param>
/// <param name="NodeId">The module-owned file node id.</param>
/// <param name="ShareType"><c>User</c>, <c>Team</c> or <c>Group</c>.</param>
/// <param name="SharedWithId">Target user, team or group id.</param>
/// <param name="Permission"><c>Read</c>, <c>ReadWrite</c> or <c>Full</c>.</param>
/// <param name="ExpiresAt">Optional expiry (UTC).</param>
/// <param name="CreatedAt">Creation time (UTC).</param>
public sealed record DncModuleFileShare(
    string ShareId,
    string NodeId,
    string ShareType,
    string SharedWithId,
    string Permission,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset CreatedAt);

/// <summary>A core-issued read-only anonymous share link for one module resource.</summary>
/// <param name="ShareId">The stable share id (use it to revoke or rotate).</param>
/// <param name="ModuleId">The owning module id.</param>
/// <param name="ResourceId">The module resource id.</param>
/// <param name="Scope">Granted scope; currently <c>viewer</c>.</param>
/// <param name="Token">The opaque public token. Shown once; the core stores only its hash.</param>
/// <param name="RelativeUrl">Site-relative public URL (<c>/s/{token}</c>).</param>
/// <param name="IssuedAt">Issue time (UTC).</param>
/// <param name="ExpiresAt">Optional expiry (UTC).</param>
public sealed record DncAnonymousShareLink(
    string ShareId,
    string ModuleId,
    string ResourceId,
    string Scope,
    string Token,
    string RelativeUrl,
    DateTimeOffset IssuedAt,
    DateTimeOffset? ExpiresAt);

/// <summary>One persisted media-library scan source.</summary>
/// <param name="SourceKind"><c>OwnedFileNode</c> or <c>SharedMount</c>.</param>
/// <param name="FolderId">Owned folder id; empty for the user's root or a shared mount.</param>
/// <param name="SharedFolderId">Admin shared-folder id for a shared mount.</param>
/// <param name="RelativePath">Path inside an admin shared folder; empty at its root.</param>
/// <param name="DisplayPath">User-facing path captured when the source was picked.</param>
/// <param name="DisplayName">User-facing name.</param>
/// <param name="Enabled">Whether the source participates in scans.</param>
public sealed record DncMediaLibrarySource(
    string SourceKind,
    string? FolderId,
    string? SharedFolderId,
    string? RelativePath,
    string DisplayPath,
    string DisplayName,
    bool Enabled);

/// <summary>One folder offered by the media-library source picker.</summary>
/// <param name="Id">The folder node id (synthetic for a virtual node).</param>
/// <param name="Name">Display name.</param>
/// <param name="NodeType"><c>Folder</c> for entries the picker can list or select.</param>
/// <param name="IsVirtual">Whether the node is synthetic.</param>
/// <param name="VirtualSourceKind">Virtual source discriminator, for example <c>AdminSharedFolder</c>.</param>
/// <param name="VirtualSourceId">Stable source id of a virtual node.</param>
/// <param name="VirtualRelativePath">Path inside a virtual source.</param>
/// <param name="IconName">Material icon name suggested by the Files module.</param>
public sealed record DncMediaLibraryFolder(
    string Id,
    string Name,
    string NodeType,
    bool IsVirtual,
    string? VirtualSourceKind,
    string? VirtualSourceId,
    string? VirtualRelativePath,
    string? IconName);

/// <summary>The outcome of starting a media-library scan.</summary>
/// <param name="Success">Whether a scan was started (or already running).</param>
/// <param name="ScanId">The poll handle when <paramref name="Success"/> is set.</param>
/// <param name="ErrorMessage">A caller-safe reason when <paramref name="Success"/> is not set.</param>
public sealed record DncMediaScanStartResult(bool Success, string? ScanId, string? ErrorMessage);

/// <summary>Live and final state of one media-library scan.</summary>
/// <param name="ScanId">The poll handle.</param>
/// <param name="Running">Whether the scan is still working.</param>
/// <param name="Canceled">Whether it stopped because cancellation was requested.</param>
/// <param name="Failed">Whether it ended in an error.</param>
/// <param name="ErrorMessage">A caller-safe reason when <paramref name="Failed"/> is set.</param>
/// <param name="Phase">The current phase label.</param>
/// <param name="CurrentFile">The file currently being indexed, when known.</param>
/// <param name="FilesDiscovered">Files found during discovery.</param>
/// <param name="FilesProcessed">Files processed so far.</param>
/// <param name="TotalFiles">Files scheduled for indexing.</param>
/// <param name="Imported">Files imported.</param>
/// <param name="FailedCount">Files that failed.</param>
/// <param name="Removed">Items removed because their files are gone.</param>
/// <param name="TotalFound">Total candidates found.</param>
/// <param name="Skipped">Candidates already indexed.</param>
/// <param name="PercentComplete">Progress percentage, 0–100.</param>
public sealed record DncMediaScanStatus(
    string ScanId,
    bool Running,
    bool Canceled,
    bool Failed,
    string? ErrorMessage,
    string Phase,
    string? CurrentFile,
    int FilesDiscovered,
    int FilesProcessed,
    int TotalFiles,
    int Imported,
    int FailedCount,
    int Removed,
    int TotalFound,
    int Skipped,
    int PercentComplete);

/// <summary>The outcome of counting or pruning media-library items.</summary>
/// <param name="Success">Whether the core completed the call.</param>
/// <param name="Count">The counted or removed item count.</param>
/// <param name="ErrorMessage">A caller-safe reason when <paramref name="Success"/> is not set.</param>
public sealed record DncMediaLibraryOperationResult(bool Success, int Count, string? ErrorMessage);

/// <summary>Bounded text extracted from one document file.</summary>
/// <param name="Found">Whether the node exists and belongs to the acting user.</param>
/// <param name="Success">Whether extraction produced text.</param>
/// <param name="Error">A caller-safe error message when the call did not produce text.</param>
/// <param name="Text">The requested text slice.</param>
/// <param name="TotalChars">Total characters in the extracted document text.</param>
/// <param name="Truncated">Whether more text follows the returned slice.</param>
/// <param name="MimeType">The MIME type used for extraction.</param>
/// <param name="Metadata">Extractor metadata (page count, sheet count, author, title, ...).</param>
public sealed record DncFileExtraction(
    bool Found,
    bool Success,
    string? Error,
    string Text,
    int TotalChars,
    bool Truncated,
    string MimeType,
    IReadOnlyDictionary<string, string> Metadata);

/// <summary>One spreadsheet row with its 1-based row number and cell text.</summary>
/// <param name="RowNumber">The 1-based row number.</param>
/// <param name="Cells">The cell text in column order.</param>
public sealed record DncFileSheetRow(int RowNumber, IReadOnlyList<string> Cells);

/// <summary>A bounded slice of a spreadsheet.</summary>
/// <param name="Found">Whether the node exists and belongs to the acting user.</param>
/// <param name="Success">Whether sheet extraction succeeded.</param>
/// <param name="Error">A caller-safe error message when the call did not succeed.</param>
/// <param name="SheetNames">All sheet names in the workbook.</param>
/// <param name="SheetName">The sheet the rows were read from.</param>
/// <param name="Rows">The returned rows.</param>
/// <param name="TotalRows">The highest populated row number in the sheet.</param>
/// <param name="MimeType">The MIME type used for extraction.</param>
public sealed record DncFileSheet(
    bool Found,
    bool Success,
    string? Error,
    IReadOnlyList<string> SheetNames,
    string? SheetName,
    IReadOnlyList<DncFileSheetRow> Rows,
    int TotalRows,
    string MimeType);

/// <summary>One content-search hit across the acting user's files.</summary>
/// <param name="NodeId">The matching file node id.</param>
/// <param name="Name">The file name.</param>
/// <param name="PathHint">An optional path hint.</param>
/// <param name="Snippet">A snippet around the match.</param>
/// <param name="Score">The relevance score.</param>
/// <param name="MimeType">The file's MIME type, when indexed.</param>
public sealed record DncContentSearchHit(
    string NodeId,
    string Name,
    string PathHint,
    string Snippet,
    double Score,
    string MimeType);

/// <summary>Result of a full-text content search across visible files.</summary>
/// <param name="Success">Whether the search ran.</param>
/// <param name="Error">A caller-safe error message when the search could not run.</param>
/// <param name="TotalCount">Total matching documents.</param>
/// <param name="Items">The matches for the requested page.</param>
public sealed record DncContentSearchResult(
    bool Success,
    string? Error,
    int TotalCount,
    IReadOnlyList<DncContentSearchHit> Items);

/// <summary>
/// The core API surface a module uses, independent of transport.
/// </summary>
/// <remarks>
/// Implemented over gRPC (<see cref="DncModuleApiClient"/>) and JSON
/// (<see cref="DncModuleRestClient"/>), and faked in memory by the SDK test harness. Module code
/// should depend on this interface so it can be unit tested without a core process.
/// </remarks>
public interface IDncModuleApi
{
    /// <summary>Gets the end user the current call is acting for.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The user context.</returns>
    Task<DncCurrentUser> GetCurrentUserAsync(CancellationToken cancellationToken = default);

    /// <summary>Looks up one user's minimal profile.</summary>
    /// <param name="userId">The user id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The profile, or <see langword="null"/> when the user is unknown.</returns>
    Task<DncModuleUser?> GetUserAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>Searches users.</summary>
    /// <param name="query">The search term.</param>
    /// <param name="maxResults">Maximum results.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The matching profiles.</returns>
    Task<IReadOnlyList<DncModuleUser>> SearchUsersAsync(
        string query,
        int maxResults = 20,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the teams the acting user belongs to. Requires the <c>ITeamDirectory</c> capability and
    /// the user's consent to <c>profile</c>.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The acting user's teams.</returns>
    Task<IReadOnlyList<DncTeam>> GetTeamsForUserAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Looks up one team. Requires the <c>ITeamDirectory</c> capability.
    /// </summary>
    /// <param name="teamId">The team id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The team, or <see langword="null"/> when it is unknown.</returns>
    Task<DncTeam?> GetTeamAsync(string teamId, CancellationToken cancellationToken = default);

    /// <summary>Sends a notification through the core's delivery pipeline.</summary>
    /// <param name="notification">The notification.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>How many recipients the core accepted.</returns>
    Task<int> SendNotificationAsync(DncNotification notification, CancellationToken cancellationToken = default);

    /// <summary>Publishes a platform event the module declared in its manifest.</summary>
    /// <param name="eventType">The event type name.</param>
    /// <param name="payloadJson">The payload JSON.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when the core accepted the event.</returns>
    Task<bool> PublishEventAsync(
        string eventType,
        string payloadJson,
        CancellationToken cancellationToken = default);

    /// <summary>Submits an entity to the core search index.</summary>
    /// <param name="entityId">The entity id.</param>
    /// <param name="remove">True to remove the entity from the index.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when the request was accepted.</returns>
    Task<bool> SubmitSearchIndexAsync(
        string entityId,
        bool remove = false,
        CancellationToken cancellationToken = default);

    /// <summary>Reads a module setting. Keys are namespaced to the authenticated module.</summary>
    /// <param name="key">The setting key.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The value, or <see langword="null"/> when it is not set.</returns>
    Task<string?> GetSettingAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Writes a module setting. Keys are namespaced to the authenticated module.</summary>
    /// <param name="key">The setting key.</param>
    /// <param name="value">The value.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when the value was stored.</returns>
    Task<bool> SetSettingAsync(
        string key,
        string value,
        CancellationToken cancellationToken = default);

    /// <summary>Writes an audit entry attributed to the authenticated module.</summary>
    /// <param name="action">The audit action.</param>
    /// <param name="entityType">The entity type.</param>
    /// <param name="entityId">The entity id.</param>
    /// <param name="description">Optional description.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when the entry was written.</returns>
    Task<bool> LogAuditAsync(
        AuditAction action,
        string entityType,
        Guid entityId,
        string? description = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists one folder of the acting user's files. Requires the <c>IFileDirectory</c> capability and
    /// the user's consent to <c>files:read</c>.
    /// </summary>
    /// <param name="parentId">Folder to list; <see langword="null"/> lists the user's root.</param>
    /// <param name="page">One-based page number.</param>
    /// <param name="pageSize">Requested page size (the core caps it).</param>
    /// <param name="scope">
    /// Which nodes to list: <c>own</c> (default), <c>shared</c> or <c>visible</c>. Shared access
    /// includes user, team and group shares, folder inheritance and excludes expired shares.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The folder's children.</returns>
    Task<IReadOnlyList<DncFileNode>> ListFilesAsync(
        string? parentId = null,
        int page = 1,
        int pageSize = 200,
        string? scope = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves metadata for one node in the acting user's files (for example to verify a folder id).
    /// Requires the <c>IFileDirectory</c> capability and the user's consent to <c>files:read</c>.
    /// Returns the same node shape as <see cref="ListFilesAsync"/>.
    /// </summary>
    /// <param name="nodeId">The file or folder node id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The node, or <see langword="null"/> when it is unknown or not owned by the user.</returns>
    Task<DncFileNode?> GetNodeInfoAsync(string nodeId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens the current content of one of the acting user's files. Requires <c>files:read</c> consent.
    /// </summary>
    /// <param name="nodeId">The file node id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A readable stream the caller owns and must dispose.</returns>
    Task<Stream> DownloadFileAsync(string nodeId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Extracts bounded text from one of the acting user's documents (PDF, DOCX, PPTX, ODT, RTF,
    /// HTML, …) through the core's out-of-process extraction worker. Requires the
    /// <c>IFileDirectory</c> capability and the user's consent to <c>files:read</c>.
    /// </summary>
    /// <param name="nodeId">The file node id.</param>
    /// <param name="offset">Zero-based character offset into the extracted text.</param>
    /// <param name="maxChars">Maximum characters to return; 0 uses the default (8000), capped at 32000.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The extracted slice and metadata.</returns>
    Task<DncFileExtraction> ExtractFileTextAsync(
        string nodeId,
        int offset = 0,
        int maxChars = 0,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads a bounded range from one of the acting user's spreadsheets (XLSX/XLSM/XLS/ODS).
    /// Requires the <c>IFileDirectory</c> capability and the user's consent to <c>files:read</c>.
    /// </summary>
    /// <param name="nodeId">The spreadsheet node id.</param>
    /// <param name="sheetName">Sheet to read; <see langword="null"/> reads the first sheet.</param>
    /// <param name="fromRow">1-based first row to return.</param>
    /// <param name="maxRows">Maximum rows to return; 0 lists sheet names only (cap 200).</param>
    /// <param name="maxColumns">Maximum columns per row (cap 30).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The sheet names and rows.</returns>
    Task<DncFileSheet> ExtractSheetAsync(
        string nodeId,
        string? sheetName = null,
        int fromRow = 1,
        int maxRows = 50,
        int maxColumns = 30,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Full-text content search across the acting user's visible files (own plus shared).
    /// Requires the <c>IFileDirectory</c> capability and the user's consent to <c>files:read</c>.
    /// </summary>
    /// <param name="query">The search text.</param>
    /// <param name="scope">Reserved for future scope filtering.</param>
    /// <param name="page">One-based page number.</param>
    /// <param name="pageSize">Requested page size (capped at 10).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The matching files.</returns>
    Task<DncContentSearchResult> SearchContentAsync(
        string query,
        string? scope = null,
        int page = 1,
        int pageSize = 10,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores a file in the acting user's files. Requires the <c>IFileWriter</c> capability and the
    /// user's consent to <c>files:write</c>.
    /// </summary>
    /// <param name="parentId">Target folder; <see langword="null"/> stores in the user's root.</param>
    /// <param name="fileName">File name (sanitized by the core).</param>
    /// <param name="contentType">MIME type.</param>
    /// <param name="content">The content, read to the end.</param>
    /// <param name="totalSize">Declared size in bytes; 0 when unknown.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stored node.</returns>
    Task<DncFileNode> UploadFileAsync(
        string? parentId,
        string fileName,
        string contentType,
        Stream content,
        long totalSize = 0,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Moves one of the acting user's files or folders to their Files trash. Requires
    /// <c>files:write</c> consent. Deleting a node that is already gone is not an error.
    /// </summary>
    /// <param name="nodeId">The node to remove.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <exception cref="DncModuleApiException">When the core refused the call.</exception>
    Task DeleteFileAsync(string nodeId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a folder in the acting user's files. Requires <c>files:write</c> consent. The core
    /// reduces <paramref name="name"/> to one path segment and rejects a name with no usable
    /// characters.
    /// </summary>
    /// <param name="parentId">Parent folder; <see langword="null"/> creates at the user's root.</param>
    /// <param name="name">Folder name.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The created folder.</returns>
    Task<DncFileNode> CreateFolderAsync(
        string? parentId,
        string name,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates (or returns the existing) module-owned Files node referencing one of this module's
    /// records. No bytes are stored in Files; the node stores this module's id, the external id and
    /// the MIME type. Requires <c>IFileWriter</c> and <c>files:write</c> consent.
    /// </summary>
    /// <param name="parentId">Target folder; <see langword="null"/> creates at the user's root.</param>
    /// <param name="fileName">Display name (sanitized by the core).</param>
    /// <param name="contentType">MIME type declared in the manifest file handler.</param>
    /// <param name="externalId">The module's stable identifier for the referenced record.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stable module-owned node.</returns>
    Task<DncFileNode> CreateModuleFileAsync(
        string? parentId,
        string fileName,
        string contentType,
        string externalId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates the display name, MIME type or external id of a node this module owns.
    /// Requires <c>IFileWriter</c> and <c>files:write</c> consent.
    /// </summary>
    /// <param name="nodeId">The module-owned node id.</param>
    /// <param name="fileName">New display name, or null to keep.</param>
    /// <param name="contentType">New MIME type, or null to keep.</param>
    /// <param name="externalId">New external id, or null to keep.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The updated node, or <see langword="null"/> when the node is not owned by this module.</returns>
    Task<DncFileNode?> UpdateModuleFileAsync(
        string nodeId,
        string? fileName = null,
        string? contentType = null,
        string? externalId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates (or updates) a user, team or group Files share on a module-owned node owned by the
    /// acting user. Requires <c>IFileWriter</c> and <c>files:write</c> consent. Unknown or foreign
    /// nodes fail with <c>NOT_FOUND</c>.
    /// </summary>
    /// <param name="nodeId">The module-owned node id.</param>
    /// <param name="shareType"><c>User</c>, <c>Team</c> or <c>Group</c>.</param>
    /// <param name="sharedWithId">Target user, team or group id.</param>
    /// <param name="permission"><c>Read</c>, <c>ReadWrite</c> or <c>Full</c>.</param>
    /// <param name="expiresAt">Optional expiry; null means no expiry.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The created or updated share.</returns>
    Task<DncModuleFileShare> CreateModuleFileShareAsync(
        string nodeId,
        string shareType,
        string sharedWithId,
        string permission = "Read",
        DateTimeOffset? expiresAt = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes matching user, team or group Files shares from a module-owned node owned by the
    /// acting user. Requires <c>IFileWriter</c> and <c>files:write</c> consent.
    /// </summary>
    /// <param name="nodeId">The module-owned node id.</param>
    /// <param name="shareType"><c>User</c>, <c>Team</c> or <c>Group</c>.</param>
    /// <param name="sharedWithId">Target user, team or group id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of share rows removed; 0 when none matched or the node is not owned.</returns>
    Task<int> DeleteModuleFileSharesAsync(
        string nodeId,
        string shareType,
        string sharedWithId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a core-issued, revocable, read-only anonymous viewer link for one module resource.
    /// Requires <c>IModuleShareLinks</c> and a verified acting user.
    /// </summary>
    /// <param name="resourceId">The module resource id (for example a board id).</param>
    /// <param name="expiresAt">Optional bounded expiry; null uses no expiry.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The created link, including the raw token shown once.</returns>
    Task<DncAnonymousShareLink> CreateAnonymousShareAsync(
        string resourceId,
        DateTimeOffset? expiresAt = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Revokes one anonymous share link owned by this module and created by the acting user.
    /// Requires <c>IModuleShareLinks</c> and a verified acting user.
    /// </summary>
    /// <param name="shareId">The share id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when the link was found and revoked.</returns>
    Task<bool> RevokeAnonymousShareAsync(
        string shareId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Rotates an anonymous share link's token, invalidating the previous token.
    /// Requires <c>IModuleShareLinks</c> and a verified acting user.
    /// </summary>
    /// <param name="shareId">The share id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The rotated link with a new token, or <see langword="null"/> when not found/active.</returns>
    Task<DncAnonymousShareLink?> RotateAnonymousShareAsync(
        string shareId,
        CancellationToken cancellationToken = default);

    /// <summary>Gets the acting user's persisted scan sources for this module's media type.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The sources.</returns>
    Task<IReadOnlyList<DncMediaLibrarySource>> GetMediaLibrarySourcesAsync(
        CancellationToken cancellationToken = default);

    /// <summary>Replaces the acting user's scan sources for this module's media type.</summary>
    /// <param name="sources">The new source list.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when the core stored the list.</returns>
    Task<bool> SetMediaLibrarySourcesAsync(
        IReadOnlyList<DncMediaLibrarySource> sources,
        CancellationToken cancellationToken = default);

    /// <summary>Lists one folder of the acting user's tree for the source picker.</summary>
    /// <param name="parentId">Folder to list; null lists the user's root.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The folders; empty when the folder is empty or unreadable.</returns>
    Task<IReadOnlyList<DncMediaLibraryFolder>> ListMediaLibraryFoldersAsync(
        string? parentId = null,
        CancellationToken cancellationToken = default);

    /// <summary>Resolves one folder (owned or virtual) for the source picker.</summary>
    /// <param name="folderId">The folder node id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The folder, or <see langword="null"/> when it is gone.</returns>
    Task<DncMediaLibraryFolder?> GetMediaLibraryFolderAsync(
        string folderId,
        CancellationToken cancellationToken = default);

    /// <summary>Starts a scan over the persisted sources.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The handle to poll, or why no scan could start.</returns>
    Task<DncMediaScanStartResult> StartMediaLibraryScanAsync(
        CancellationToken cancellationToken = default);

    /// <summary>Polls one scan started by this module for the acting user.</summary>
    /// <param name="scanId">The handle returned by <see cref="StartMediaLibraryScanAsync"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The status, or <see langword="null"/> when the handle is unknown.</returns>
    Task<DncMediaScanStatus?> GetMediaLibraryScanStatusAsync(
        string scanId,
        CancellationToken cancellationToken = default);

    /// <summary>Requests cancellation of one running scan.</summary>
    /// <param name="scanId">The scan handle.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when the handle matched a scan.</returns>
    Task<bool> CancelMediaLibraryScanAsync(
        string scanId,
        CancellationToken cancellationToken = default);

    /// <summary>Counts indexed items that would be unreachable under the supplied sources.</summary>
    /// <param name="sources">The sources that would remain.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The count, or a caller-safe error.</returns>
    Task<DncMediaLibraryOperationResult> CountMediaLibraryItemsNotInSourcesAsync(
        IReadOnlyList<DncMediaLibrarySource> sources,
        CancellationToken cancellationToken = default);

    /// <summary>Removes indexed items reachable only through sources no longer configured.</summary>
    /// <param name="sources">The sources that remain.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The removed count, or a caller-safe error.</returns>
    Task<DncMediaLibraryOperationResult> PruneMediaLibraryItemsNotInSourcesAsync(
        IReadOnlyList<DncMediaLibrarySource> sources,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes one allowlisted administration operation for the acting user. Requires the
    /// privileged <c>IAdminOperations</c> capability and the acting user's Administrator role.
    /// </summary>
    /// <param name="request">The named operation and typed arguments.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The outcome, including a caller-safe error when not successful.</returns>
    Task<DncAdminOperationResult> ExecuteAdminOperationAsync(
        DncAdminOperationRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// A named, typed administration operation request sent to the core.
/// </summary>
/// <param name="Operation">One of the allowlisted operation names.</param>
/// <param name="ModuleId">Optional target module id.</param>
/// <param name="Lines">Optional log line count.</param>
/// <param name="Level">Optional log level filter.</param>
/// <param name="ConversationId">Optional conversation id for audit correlation.</param>
/// <param name="Component">Optional component name for component.status / component.restart.</param>
public sealed record DncAdminOperationRequest(
    string Operation,
    string? ModuleId = null,
    int? Lines = null,
    string? Level = null,
    string? ConversationId = null,
    string? Component = null);

/// <summary>
/// The core's outcome for an administration operation.
/// </summary>
/// <param name="Succeeded">Whether the operation completed successfully.</param>
/// <param name="Status">The outcome status name.</param>
/// <param name="Output">Model-facing output when successful.</param>
/// <param name="ErrorMessage">Caller-safe error message otherwise.</param>
public sealed record DncAdminOperationResult(
    bool Succeeded,
    string Status,
    string? Output,
    string? ErrorMessage);
