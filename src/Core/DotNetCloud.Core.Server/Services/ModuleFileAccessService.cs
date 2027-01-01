using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.DTOs.Search;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Modules.FileHandlers;
using DotNetCloud.Core.Search;
using DotNetCloud.Core.Search.Services;
using DotNetCloud.Core.Server.Grpc.ModuleAccess;
using DotNetCloud.Core.Server.ModuleLoading;
using DotNetCloud.Core.Services.ModuleApis;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Server.Services;

/// <summary>
/// The core half of the <see cref="IFileDirectory"/> / <see cref="IFileWriter"/> capabilities: it
/// brokers a module's request to the Files module on the acting user's behalf.
/// </summary>
/// <remarks>
/// <para>
/// Two checks stand in front of every call, and neither can be performed by the caller:
/// the capability grant (enforced by <c>ModuleAccessInterceptor</c> from the RPC mapping in
/// <see cref="CapabilityCatalog"/>) and the per-user consent to <c>files:read</c>/<c>files:write</c>
/// (enforced here, because only the handler knows which user the call is for).
/// </para>
/// <para>
/// The Files module is reached over its own gRPC surface, never by touching its database or process.
/// A failure there is translated into a gRPC status so a module sees the same stable codes it gets
/// from every other core call — "the file is gone" (NotFound) and "file access is unavailable"
/// (Unavailable) are deliberately different answers.
/// </para>
/// </remarks>
internal sealed class ModuleFileAccessService
{
    /// <summary>Largest single file a module may store through <see cref="IFileWriter"/>.</summary>
    internal const long MaxUploadBytes = 100L * 1024 * 1024;

    /// <summary>Largest page of directory entries one call may request.</summary>
    internal const int MaxPageSize = 500;

    /// <summary>Page size used when the caller does not ask for one.</summary>
    internal const int DefaultPageSize = 200;

    /// <summary>Largest file read for document extraction (10 MB).</summary>
    internal const long MaxExtractBytes = 10L * 1024 * 1024;

    /// <summary>Largest extracted text slice one call may request.</summary>
    internal const int MaxExtractChars = 32_000;

    /// <summary>Default extracted text slice.</summary>
    internal const int DefaultExtractChars = 8_000;

    /// <summary>Largest content-search page size.</summary>
    internal const int MaxSearchPageSize = 10;

    /// <summary>Default content-search page size.</summary>
    internal const int DefaultSearchPageSize = 10;

    /// <summary>Longest content-search query accepted.</summary>
    internal const int MaxSearchQueryChars = 256;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ModuleConsentPolicy _consentPolicy;
    private readonly IModuleManifestRegistry _manifests;
    private readonly ILogger<ModuleFileAccessService> _logger;

    /// <summary>Initializes a new instance of the <see cref="ModuleFileAccessService"/> class.</summary>
    /// <param name="scopeFactory">Scope factory used to resolve the scoped Files client.</param>
    /// <param name="consentPolicy">Consent policy for the <c>files:read</c>/<c>files:write</c> scopes.</param>
    /// <param name="manifests">Manifest registry used to validate declared file handler MIME types.</param>
    /// <param name="logger">Logger.</param>
    public ModuleFileAccessService(
        IServiceScopeFactory scopeFactory,
        ModuleConsentPolicy consentPolicy,
        IModuleManifestRegistry manifests,
        ILogger<ModuleFileAccessService> logger)
    {
        _scopeFactory = scopeFactory;
        _consentPolicy = consentPolicy;
        _manifests = manifests;
        _logger = logger;
    }

    /// <summary>Lists one folder of the acting user's files.</summary>
    /// <param name="moduleId">The authenticated module.</param>
    /// <param name="userId">The acting user, from the verified assertion.</param>
    /// <param name="parentId">Folder to list; <see langword="null"/> lists the user's root.</param>
    /// <param name="page">One-based page number.</param>
    /// <param name="pageSize">Page size.</param>
    /// <param name="scope">Listing scope: <c>own</c> (default), <c>shared</c> or <c>visible</c>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The folder listing.</returns>
    public async Task<FileListResult> ListAsync(
        string moduleId,
        Guid userId,
        Guid? parentId,
        int page,
        int pageSize,
        string? scope,
        CancellationToken cancellationToken)
    {
        if (!FileListScopes.TryNormalize(scope, out var normalizedScope))
        {
            throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                "scope must be 'own', 'shared' or 'visible'."));
        }

        await RequireConsentAsync(moduleId, userId, ModuleScopes.FilesRead, cancellationToken);

        // Normalize here rather than trusting the caller: an unbounded page size is a cheap way for a
        // module to make the core pull a whole file tree out of the Files module.
        var safePage = page > 0 ? page : 1;
        var safePageSize = pageSize > 0 ? Math.Min(pageSize, MaxPageSize) : DefaultPageSize;

        using var scopeFactoryScope = _scopeFactory.CreateScope();
        var files = scopeFactoryScope.ServiceProvider.GetRequiredService<IFilesApiClient>();

        var result = await files.ListChildrenAsync(
            userId, parentId, safePage, safePageSize, normalizedScope, cancellationToken);
        ThrowIfFailed(result.Status, result.ErrorMessage, "list files");

        return result;
    }

    /// <summary>Opens the current content of one of the acting user's files.</summary>
    /// <param name="moduleId">The authenticated module.</param>
    /// <param name="userId">The acting user, from the verified assertion.</param>
    /// <param name="nodeId">The file node.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The content stream; the caller owns it.</returns>
    public async Task<FileReadResult> OpenReadAsync(
        string moduleId,
        Guid userId,
        Guid nodeId,
        CancellationToken cancellationToken)
    {
        await RequireConsentAsync(moduleId, userId, ModuleScopes.FilesRead, cancellationToken);

        using var scope = _scopeFactory.CreateScope();
        var files = scope.ServiceProvider.GetRequiredService<IFilesApiClient>();

        var result = await files.OpenReadAsync(userId, nodeId, cancellationToken);
        ThrowIfFailed(result.Status, result.ErrorMessage, "read file");

        return result;
    }

    /// <summary>
    /// Resolves metadata for one node in the acting user's files (the broker behind
    /// <see cref="IFileDirectory.GetFileInfoAsync"/>). Requires <c>files:read</c> consent.
    /// </summary>
    /// <param name="moduleId">The authenticated module.</param>
    /// <param name="userId">The acting user, from the verified assertion.</param>
    /// <param name="nodeId">The file or folder node.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The node metadata, or <see langword="null"/> when it is unknown or not owned by the user.</returns>
    public async Task<FileNodeInfo?> GetNodeInfoAsync(
        string moduleId,
        Guid userId,
        Guid nodeId,
        CancellationToken cancellationToken)
    {
        await RequireConsentAsync(moduleId, userId, ModuleScopes.FilesRead, cancellationToken);

        using var scope = _scopeFactory.CreateScope();
        var files = scope.ServiceProvider.GetRequiredService<IFilesApiClient>();

        var result = await files.GetNodeAsync(userId, nodeId, cancellationToken);
        if (result.Status == FilesAccessStatus.NotFound)
        {
            return null;
        }

        ThrowIfFailed(result.Status, result.ErrorMessage, "get file info");
        return result.Node;
    }

    /// <summary>
    /// Extracts bounded text from one of the acting user's documents (PDF, DOCX, PPTX, ODT, RTF,
    /// HTML, …) through the out-of-process extraction worker. Requires <c>files:read</c> consent.
    /// </summary>
    /// <param name="moduleId">The authenticated module.</param>
    /// <param name="userId">The acting user, from the verified assertion.</param>
    /// <param name="nodeId">The file node.</param>
    /// <param name="offset">Zero-based character offset into the extracted text.</param>
    /// <param name="maxChars">Maximum characters to return; 0 uses the default (8000), capped at 32000.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The extracted slice and metadata.</returns>
    public async Task<FileExtractionResult> ExtractTextAsync(
        string moduleId,
        Guid userId,
        Guid nodeId,
        int offset,
        int maxChars,
        CancellationToken cancellationToken)
    {
        var safeOffset = Math.Max(0, offset);
        var safeMax = maxChars <= 0 ? DefaultExtractChars : Math.Min(maxChars, MaxExtractChars);

        var node = await GetNodeInfoAsync(moduleId, userId, nodeId, cancellationToken);
        if (node is null)
        {
            return new FileExtractionResult
            {
                Status = FilesAccessStatus.NotFound,
                ErrorMessage = "The file does not exist, was deleted, or does not belong to the acting user."
            };
        }

        if (!string.Equals(node.NodeType, "File", StringComparison.OrdinalIgnoreCase))
        {
            return new FileExtractionResult
            {
                Status = FilesAccessStatus.Failed,
                ErrorMessage = "Only files can be extracted."
            };
        }

        if (node.Size > MaxExtractBytes)
        {
            return new FileExtractionResult
            {
                Status = FilesAccessStatus.Failed,
                ErrorMessage = "The file is larger than 10 MB and cannot be extracted."
            };
        }

        var bytes = await ReadFileBytesAsync(moduleId, userId, nodeId, cancellationToken);
        if (bytes is null)
        {
            return new FileExtractionResult
            {
                Status = FilesAccessStatus.Failed,
                ErrorMessage = "The file is larger than 10 MB and cannot be extracted."
            };
        }

        using var scope = _scopeFactory.CreateScope();
        var extraction = scope.ServiceProvider.GetService<IExtractionService>();
        if (extraction is null)
        {
            return new FileExtractionResult
            {
                Status = FilesAccessStatus.Failed,
                ErrorMessage = "Document extraction is unavailable right now."
            };
        }

        var mimeType = string.IsNullOrWhiteSpace(node.MimeType) ? "application/octet-stream" : node.MimeType;
        ExtractedContent? extracted;
        try
        {
            extracted = await extraction.ExtractAsync(bytes, mimeType, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "Document extraction failed with {ExceptionType}",
                ex.GetType().Name);
            extracted = null;
        }

        if (extracted is null)
        {
            return new FileExtractionResult
            {
                Status = FilesAccessStatus.Failed,
                ErrorMessage = "No extractor supports this file type or extraction failed.",
                MimeType = mimeType
            };
        }

        var text = extracted.Text ?? string.Empty;
        var total = text.Length;
        var slice = safeOffset >= total
            ? string.Empty
            : text.Substring(safeOffset, Math.Min(safeMax, total - safeOffset));

        return new FileExtractionResult
        {
            Status = FilesAccessStatus.Success,
            Success = true,
            Text = slice,
            TotalChars = total,
            Truncated = safeOffset + slice.Length < total,
            MimeType = mimeType,
            Metadata = extracted.Metadata
        };
    }

    /// <summary>
    /// Reads a bounded range from one of the acting user's spreadsheets (XLSX/XLSM/XLS/ODS).
    /// Requires <c>files:read</c> consent.
    /// </summary>
    /// <param name="moduleId">The authenticated module.</param>
    /// <param name="userId">The acting user, from the verified assertion.</param>
    /// <param name="nodeId">The file node.</param>
    /// <param name="sheetName">Sheet to read; <see langword="null"/> reads the first sheet.</param>
    /// <param name="fromRow">1-based first row to return.</param>
    /// <param name="maxRows">Maximum rows to return; 0 lists sheet names only.</param>
    /// <param name="maxColumns">Maximum columns per row; 0 uses the default (30).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The sheet names and the requested rows.</returns>
    public async Task<FileSheetResult> ExtractSheetAsync(
        string moduleId,
        Guid userId,
        Guid nodeId,
        string? sheetName,
        int fromRow,
        int maxRows,
        int maxColumns,
        CancellationToken cancellationToken)
    {
        var node = await GetNodeInfoAsync(moduleId, userId, nodeId, cancellationToken);
        if (node is null)
        {
            return new FileSheetResult
            {
                Status = FilesAccessStatus.NotFound,
                ErrorMessage = "The file does not exist, was deleted, or does not belong to the acting user."
            };
        }

        if (!string.Equals(node.NodeType, "File", StringComparison.OrdinalIgnoreCase))
        {
            return new FileSheetResult
            {
                Status = FilesAccessStatus.Failed,
                ErrorMessage = "Only files can be read as spreadsheets."
            };
        }

        if (node.Size > MaxExtractBytes)
        {
            return new FileSheetResult
            {
                Status = FilesAccessStatus.Failed,
                ErrorMessage = "The file is larger than 10 MB and cannot be extracted."
            };
        }

        var bytes = await ReadFileBytesAsync(moduleId, userId, nodeId, cancellationToken);
        if (bytes is null)
        {
            return new FileSheetResult
            {
                Status = FilesAccessStatus.Failed,
                ErrorMessage = "The file is larger than 10 MB and cannot be extracted."
            };
        }

        using var scope = _scopeFactory.CreateScope();
        var extraction = scope.ServiceProvider.GetService<IExtractionService>();
        if (extraction is null)
        {
            return new FileSheetResult
            {
                Status = FilesAccessStatus.Failed,
                ErrorMessage = "Document extraction is unavailable right now."
            };
        }

        var mimeType = string.IsNullOrWhiteSpace(node.MimeType) ? "application/octet-stream" : node.MimeType;
        ExtractedSheet? sheet;
        try
        {
            sheet = await extraction.ExtractSheetAsync(
                bytes,
                mimeType,
                string.IsNullOrWhiteSpace(sheetName) ? null : sheetName,
                Math.Max(1, fromRow),
                maxRows < 0 ? 0 : maxRows,
                maxColumns <= 0 ? 30 : maxColumns,
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "Spreadsheet extraction failed with {ExceptionType}",
                ex.GetType().Name);
            sheet = null;
        }

        if (sheet is null)
        {
            return new FileSheetResult
            {
                Status = FilesAccessStatus.Failed,
                ErrorMessage = "The file is not a supported spreadsheet (XLSX, XLS or ODS) or it could not be read.",
                MimeType = mimeType
            };
        }

        return new FileSheetResult
        {
            Status = FilesAccessStatus.Success,
            Success = true,
            SheetNames = sheet.SheetNames,
            SheetName = sheet.SheetName,
            Rows = sheet.Rows,
            TotalRows = sheet.TotalRows,
            MimeType = mimeType
        };
    }

    /// <summary>
    /// Full-text content search across the acting user's visible files (own plus shared), using
    /// the existing search index with the user's visibility filter. Requires <c>files:read</c> consent.
    /// </summary>
    /// <param name="moduleId">The authenticated module.</param>
    /// <param name="userId">The acting user, from the verified assertion.</param>
    /// <param name="query">The search text.</param>
    /// <param name="page">One-based page number.</param>
    /// <param name="pageSize">Requested page size (capped at 10).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The matching files for the requested page.</returns>
    public async Task<ContentSearchResult> SearchContentAsync(
        string moduleId,
        Guid userId,
        string? query,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        await RequireConsentAsync(moduleId, userId, ModuleScopes.FilesRead, cancellationToken);

        var text = (query ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return new ContentSearchResult
            {
                Status = FilesAccessStatus.Failed,
                ErrorMessage = "A non-empty search query is required."
            };
        }

        if (text.Length > MaxSearchQueryChars)
        {
            text = text[..MaxSearchQueryChars];
        }

        var safePage = Math.Max(1, page);
        var safePageSize = pageSize <= 0 ? DefaultSearchPageSize : Math.Min(pageSize, MaxSearchPageSize);

        using var scope = _scopeFactory.CreateScope();
        var search = scope.ServiceProvider.GetService<SearchQueryService>();
        if (search is null)
        {
            return new ContentSearchResult
            {
                Status = FilesAccessStatus.Failed,
                ErrorMessage = "Content search is unavailable right now."
            };
        }

        IReadOnlyList<Guid> groupIds = [];
        var groups = scope.ServiceProvider.GetService<IGroupDirectory>();
        if (groups is not null)
        {
            try
            {
                groupIds = (await groups.GetGroupsForUserAsync(userId, cancellationToken))
                    .Select(group => group.Id)
                    .Distinct()
                    .ToArray();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    "Resolving group visibility for content search failed ({ExceptionType})",
                    ex.GetType().Name);
            }
        }

        var result = await search.SearchAsync(
            new SearchQuery
            {
                QueryText = text,
                ModuleFilter = "files",
                UserId = userId,
                GroupIds = groupIds,
                Page = safePage,
                PageSize = safePageSize
            },
            cancellationToken);

        return new ContentSearchResult
        {
            Status = FilesAccessStatus.Success,
            Success = true,
            Total = result.TotalCount,
            Hits = result.Items.Select(item => new ContentSearchHit
            {
                NodeId = item.EntityId,
                Name = item.Title,
                PathHint = item.Metadata.TryGetValue("Path", out var path) ? path : string.Empty,
                Snippet = item.Snippet,
                Score = item.RelevanceScore,
                MimeType = item.Metadata.TryGetValue("MimeType", out var mime) ? mime : string.Empty
            }).ToArray()
        };
    }

    private async Task<byte[]?> ReadFileBytesAsync(
        string moduleId,
        Guid userId,
        Guid nodeId,
        CancellationToken cancellationToken)
    {
        var read = await OpenReadAsync(moduleId, userId, nodeId, cancellationToken);
        if (read.Content is null)
        {
            throw new RpcException(new Status(StatusCode.NotFound, "The file has no readable content."));
        }

        await using var content = read.Content;
        using var buffer = new MemoryStream();
        var chunk = new byte[32 * 1024];
        int count;
        while ((count = await content.ReadAsync(chunk.AsMemory(), cancellationToken)) > 0)
        {
            if (buffer.Length + count > MaxExtractBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, count);
        }

        return buffer.ToArray();
    }

    /// <summary>Stores content in the acting user's files.</summary>
    /// <param name="moduleId">The authenticated module.</param>
    /// <param name="userId">The acting user, from the verified assertion.</param>
    /// <param name="parentId">Target folder; <see langword="null"/> stores in the user's root.</param>
    /// <param name="fileName">File name.</param>
    /// <param name="contentType">MIME type.</param>
    /// <param name="content">The bytes to store.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stored node.</returns>
    public async Task<FileWriteResult> SaveAsync(
        string moduleId,
        Guid userId,
        Guid? parentId,
        string fileName,
        string contentType,
        Stream content,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);

        var safeName = SanitizeFileName(fileName);

        await RequireConsentAsync(moduleId, userId, ModuleScopes.FilesWrite, cancellationToken);

        using var scope = _scopeFactory.CreateScope();
        var files = scope.ServiceProvider.GetRequiredService<IFilesApiClient>();

        // Enforced here so every path — gRPC streaming and the REST /files upload — shares one cap.
        using var limited = new LimitedReadStream(content, MaxUploadBytes);
        var result = await files.UploadFileAsync(
            userId,
            parentId,
            safeName,
            string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType,
            limited,
            cancellationToken);

        ThrowIfFailed(result.Status, result.ErrorMessage, "save file");

        return result;
    }

    /// <summary>
    /// Pass-through read stream that rejects content larger than the module upload cap instead of
    /// buffering it.
    /// </summary>
    private sealed class LimitedReadStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _limit;
        private long _read;

        public LimitedReadStream(Stream inner, long limit)
        {
            _inner = inner;
            _limit = limit;
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _read;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = _inner.Read(buffer, offset, count);
            Track(read);
            return read;
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            var read = await _inner.ReadAsync(buffer, cancellationToken);
            Track(read);
            return read;
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private void Track(int read)
        {
            _read += read;
            if (_read > _limit)
            {
                throw new RpcException(new Status(
                    StatusCode.InvalidArgument,
                    $"A module may store at most {_limit} bytes in one call."));
            }
        }
    }

    /// <summary>
    /// Creates (or returns the existing) module-owned Files node referencing a module record.
    /// </summary>
    /// <param name="moduleId">The authenticated module.</param>
    /// <param name="userId">The acting user, from the verified assertion.</param>
    /// <param name="parentId">Target folder; <see langword="null"/> creates at the user's root.</param>
    /// <param name="fileName">Display name.</param>
    /// <param name="contentType">MIME type declared by the manifest handler.</param>
    /// <param name="externalId">The module's stable record id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The created or existing node.</returns>
    public async Task<FileWriteResult> CreateModuleFileAsync(
        string moduleId,
        Guid userId,
        Guid? parentId,
        string fileName,
        string contentType,
        string externalId,
        CancellationToken cancellationToken)
    {
        var safeName = SanitizeFileName(fileName);
        var safeMime = SanitizeContentType(contentType);
        var safeExternalId = SanitizeExternalId(externalId);

        RequireDeclaredFileHandler(moduleId, safeMime);

        await RequireConsentAsync(moduleId, userId, ModuleScopes.FilesWrite, cancellationToken);

        using var scope = _scopeFactory.CreateScope();
        var files = scope.ServiceProvider.GetRequiredService<IFilesApiClient>();

        var result = await files.CreateModuleFileAsync(
            userId,
            parentId,
            safeName,
            safeMime,
            moduleId,
            safeExternalId,
            cancellationToken);

        ThrowIfFailed(result.Status, result.ErrorMessage, "create module file");
        return result;
    }

    /// <summary>
    /// Updates a module-owned Files node owned by the calling module.
    /// </summary>
    /// <param name="moduleId">The authenticated module.</param>
    /// <param name="userId">The acting user, from the verified assertion.</param>
    /// <param name="nodeId">The node id.</param>
    /// <param name="fileName">New display name, or <see langword="null"/>.</param>
    /// <param name="contentType">New MIME type, or <see langword="null"/>.</param>
    /// <param name="externalId">New external id, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The updated node.</returns>
    public async Task<FileWriteResult> UpdateModuleFileAsync(
        string moduleId,
        Guid userId,
        Guid nodeId,
        string? fileName,
        string? contentType,
        string? externalId,
        CancellationToken cancellationToken)
    {
        var safeName = fileName is null ? null : SanitizeFileName(fileName);
        var safeMime = contentType is null ? null : SanitizeContentType(contentType);
        var safeExternalId = externalId is null ? null : SanitizeExternalId(externalId);

        await RequireConsentAsync(moduleId, userId, ModuleScopes.FilesWrite, cancellationToken);

        using var scope = _scopeFactory.CreateScope();
        var files = scope.ServiceProvider.GetRequiredService<IFilesApiClient>();

        var result = await files.UpdateModuleFileAsync(
            userId,
            nodeId,
            moduleId,
            safeName,
            safeMime,
            safeExternalId,
            cancellationToken);

        ThrowIfFailed(result.Status, result.ErrorMessage, "update module file");
        return result;
    }

    /// <summary>
    /// Creates (or updates) a user, team or group Files share on a module-owned node owned by the
    /// acting user. Requires <c>files:write</c> consent.
    /// </summary>
    /// <param name="moduleId">The authenticated module.</param>
    /// <param name="userId">The acting user, from the verified assertion.</param>
    /// <param name="nodeId">The module-owned node.</param>
    /// <param name="shareType">Target kind.</param>
    /// <param name="sharedWithId">Target user, team or group id.</param>
    /// <param name="permission">Permission to grant.</param>
    /// <param name="expiresAt">Optional expiry.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The created or updated share.</returns>
    public async Task<ModuleFileShareInfo> CreateModuleFileShareAsync(
        string moduleId,
        Guid userId,
        Guid nodeId,
        ModuleFileShareType shareType,
        Guid sharedWithId,
        ModuleFileSharePermission permission,
        DateTimeOffset? expiresAt,
        CancellationToken cancellationToken)
    {
        await RequireConsentAsync(moduleId, userId, ModuleScopes.FilesWrite, cancellationToken);

        using var scope = _scopeFactory.CreateScope();
        var files = scope.ServiceProvider.GetRequiredService<IFilesApiClient>();

        var result = await files.CreateModuleFileShareAsync(
            userId,
            nodeId,
            moduleId,
            shareType,
            sharedWithId,
            permission,
            expiresAt,
            cancellationToken);

        ThrowIfFailed(result.Status, result.ErrorMessage, "create module file share");

        return result.Share ?? throw new RpcException(new Status(
            StatusCode.Internal,
            "The Files module did not return the created share."));
    }

    /// <summary>
    /// Removes matching user, team or group Files shares from a module-owned node owned by the
    /// acting user. Requires <c>files:write</c> consent.
    /// </summary>
    /// <param name="moduleId">The authenticated module.</param>
    /// <param name="userId">The acting user, from the verified assertion.</param>
    /// <param name="nodeId">The module-owned node.</param>
    /// <param name="shareType">Target kind to remove.</param>
    /// <param name="sharedWithId">Target id to remove.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of rows removed; 0 when none matched or the node is not owned.</returns>
    public async Task<int> DeleteModuleFileSharesAsync(
        string moduleId,
        Guid userId,
        Guid nodeId,
        ModuleFileShareType shareType,
        Guid sharedWithId,
        CancellationToken cancellationToken)
    {
        await RequireConsentAsync(moduleId, userId, ModuleScopes.FilesWrite, cancellationToken);

        using var scope = _scopeFactory.CreateScope();
        var files = scope.ServiceProvider.GetRequiredService<IFilesApiClient>();

        var result = await files.DeleteModuleFileSharesAsync(
            userId,
            nodeId,
            moduleId,
            shareType,
            sharedWithId,
            cancellationToken);

        if (result.Status == FilesAccessStatus.NotFound)
        {
            return 0;
        }

        ThrowIfFailed(result.Status, result.ErrorMessage, "delete module file shares");
        return result.Removed;
    }

    /// <summary>
    /// Moves one node of the acting user's files to that user's Files trash.
    /// </summary>
    /// <param name="moduleId">The authenticated module.</param>
    /// <param name="userId">The acting user, from the verified assertion.</param>
    /// <param name="nodeId">The node to remove.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The outcome; a node that is already gone answers <see cref="FilesAccessStatus.NotFound"/>.</returns>
    public async Task<FileDeleteResult> DeleteAsync(
        string moduleId,
        Guid userId,
        Guid nodeId,
        CancellationToken cancellationToken)
    {
        await RequireConsentAsync(moduleId, userId, ModuleScopes.FilesWrite, cancellationToken);

        using var scope = _scopeFactory.CreateScope();
        var files = scope.ServiceProvider.GetRequiredService<IFilesApiClient>();

        var result = await files.DeleteNodeAsync(userId, nodeId, cancellationToken);

        // Deleting something that is already gone is the caller's intended end state, not an error.
        if (result.Status == FilesAccessStatus.NotFound)
        {
            return result;
        }

        ThrowIfFailed(result.Status, result.ErrorMessage, "delete file");

        return result;
    }

    /// <summary>
    /// Creates a folder in the acting user's files.
    /// </summary>
    /// <param name="moduleId">The authenticated module.</param>
    /// <param name="userId">The acting user, from the verified assertion.</param>
    /// <param name="parentId">Parent folder; <see langword="null"/> creates at the user's root.</param>
    /// <param name="name">Folder name.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The created folder.</returns>
    public async Task<FileWriteResult> CreateFolderAsync(
        string moduleId,
        Guid userId,
        Guid? parentId,
        string name,
        CancellationToken cancellationToken)
    {
        var safeName = SanitizeFolderName(name)
            ?? throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                "The folder name has no usable characters."));

        await RequireConsentAsync(moduleId, userId, ModuleScopes.FilesWrite, cancellationToken);

        using var scope = _scopeFactory.CreateScope();
        var files = scope.ServiceProvider.GetRequiredService<IFilesApiClient>();

        var result = await files.CreateFolderAsync(userId, parentId, safeName, cancellationToken);
        ThrowIfFailed(result.Status, result.ErrorMessage, "create folder");

        return result;
    }

    /// <summary>
    /// Rejects a module-owned file node whose MIME type is not declared by the module's manifest
    /// <c>fileHandlers</c>; such a node would immediately resolve as <c>HandlerUnavailable</c>.
    /// </summary>
    /// <param name="moduleId">The authenticated module id.</param>
    /// <param name="mimeType">The sanitized MIME type.</param>
    private void RequireDeclaredFileHandler(string moduleId, string mimeType)
    {
        var manifest = _manifests.GetManifest(moduleId);
        var declared = manifest?.FileHandlers.Any(handler =>
            (string.IsNullOrWhiteSpace(handler.ModuleId)
                || string.Equals(handler.ModuleId, moduleId, StringComparison.Ordinal))
            && string.Equals(handler.MimeType, mimeType.Trim(), StringComparison.OrdinalIgnoreCase)) ?? false;

        if (!declared)
        {
            throw new RpcException(new Status(
                StatusCode.FailedPrecondition,
                "The content type is not declared in this module's manifest fileHandlers."));
        }
    }

    private async Task RequireConsentAsync(
        string moduleId,
        Guid userId,
        string scope,
        CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty)
        {
            throw new RpcException(new Status(
                StatusCode.Unauthenticated,
                "File access needs a verified end-user identity; this call carries none."));
        }

        var missing = await _consentPolicy.GetMissingConsentScopesAsync(
            moduleId,
            userId,
            [scope],
            cancellationToken);

        if (missing.Count > 0)
        {
            throw ModuleConsentPolicy.CreateConsentRequiredException(missing);
        }
    }

    private void ThrowIfFailed(FilesAccessStatus status, string? errorMessage, string operation)
    {
        switch (status)
        {
            case FilesAccessStatus.Success:
                return;

            case FilesAccessStatus.NotFound:
                throw new RpcException(new Status(
                    StatusCode.NotFound,
                    "The file does not exist, was deleted, or does not belong to the acting user."));

            case FilesAccessStatus.Unavailable:
                throw new RpcException(new Status(
                    StatusCode.Unavailable,
                    "File access is unavailable: the Files module is not running."));

            default:
                _logger.LogWarning(
                    "Files module failed to {Operation}: {Message}",
                    operation,
                    LogSanitizer.Sanitize(errorMessage ?? "no message"));

                throw new RpcException(new Status(
                    StatusCode.FailedPrecondition,
                    string.IsNullOrWhiteSpace(errorMessage)
                        ? "The Files module rejected the request."
                        : errorMessage));
        }
    }

    /// <summary>
    /// Reduces a module-supplied name to one path segment: no directory separators, no traversal,
    /// no control characters, and a bounded length.
    /// </summary>
    /// <param name="fileName">The proposed name.</param>
    /// <returns>A safe file name.</returns>
    private static string SanitizeFileName(string fileName)
    {
        var name = Path.GetFileName(fileName.Replace('\\', '/'));

        var cleaned = new string(name
            .Where(character => !char.IsControl(character))
            .ToArray())
            .Trim();

        if (cleaned is "" or "." or "..")
        {
            cleaned = "attachment";
        }

        return cleaned.Length <= 255 ? cleaned : cleaned[..255];
    }

    /// <summary>Validates the module's external record identifier.</summary>
    /// <param name="externalId">The proposed id.</param>
    /// <returns>A trimmed printable id of at most 200 characters.</returns>
    private static string SanitizeExternalId(string externalId)
    {
        if (string.IsNullOrWhiteSpace(externalId))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "external_id is required."));
        }

        var cleaned = new string(externalId.Trim().Where(ch => !char.IsControl(ch)).ToArray());
        if (cleaned.Length is 0 or > 200)
        {
            throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                "external_id must be between 1 and 200 printable characters."));
        }

        return cleaned;
    }

    /// <summary>Normalizes a module-supplied MIME type.</summary>
    /// <param name="contentType">The proposed content type.</param>
    /// <returns>A printable content type of at most 255 characters.</returns>
    private static string SanitizeContentType(string contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return "application/octet-stream";
        }

        var cleaned = new string(contentType.Trim().Where(ch => !char.IsControl(ch)).ToArray());
        if (cleaned.Length == 0)
        {
            return "application/octet-stream";
        }

        return cleaned.Length <= 255 ? cleaned : cleaned[..255];
    }

    /// <summary>
    /// Reduces a module-supplied folder name to one path segment, or rejects it when nothing usable
    /// remains. Unlike a file name there is no generic fallback: a folder the user cannot recognise
    /// is worse than a clear rejection.
    /// </summary>
    /// <param name="name">The proposed name.</param>
    /// <returns>A safe folder name, or <see langword="null"/> when the input has no usable characters.</returns>
    private static string? SanitizeFolderName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var segment = Path.GetFileName(name.Replace('\\', '/'));

        var cleaned = new string(segment
            .Where(character => !char.IsControl(character))
            .ToArray())
            .Trim();

        if (cleaned is "" or "." or "..")
        {
            return null;
        }

        return cleaned.Length <= 255 ? cleaned : cleaned[..255];
    }
}
