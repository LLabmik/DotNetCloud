using System.Security;
using System.Text.Json;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Api;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Modules.AI.Data.Services;

/// <summary>Shared helpers for the files tools' JSON arguments and node projections.</summary>
internal static class FileToolJson
{
    public static object Node(DncFileNode node) => new
    {
        id = node.Id,
        name = node.Name,
        nodeType = node.NodeType,
        mimeType = node.MimeType,
        size = node.Size,
        parentId = node.ParentId,
        updatedAt = node.UpdatedAt,
    };

    public static bool TryGetGuid(JsonElement args, string name, out Guid value)
    {
        value = default;
        return args.ValueKind == JsonValueKind.Object
            && args.TryGetProperty(name, out var element)
            && element.ValueKind == JsonValueKind.String
            && Guid.TryParse(element.GetString(), out value)
            && value != Guid.Empty;
    }

    public static bool TryGetString(JsonElement args, string name, out string? value)
    {
        value = null;
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var element))
        {
            return false;
        }

        if (element.ValueKind == JsonValueKind.Null)
        {
            return false;
        }

        value = element.ValueKind == JsonValueKind.String ? element.GetString() : null;
        return value is not null;
    }

    public static bool TryGetInt(JsonElement args, string name, out int value)
    {
        value = 0;
        return args.ValueKind == JsonValueKind.Object
            && args.TryGetProperty(name, out var element)
            && element.ValueKind == JsonValueKind.Number
            && element.TryGetInt32(out value);
    }

    public static FileListScope ParseScope(string? scope)
    {
        return scope?.Trim().ToLowerInvariant() switch
        {
            "own" => FileListScope.Own,
            "shared" => FileListScope.Shared,
            _ => FileListScope.Visible,
        };
    }

    public static bool IsValidScope(string? scope) =>
        string.IsNullOrWhiteSpace(scope)
        || scope.Trim().ToLowerInvariant() is "own" or "shared" or "visible";
}

/// <summary>
/// <c>files.list(scope?, folderId?, page?)</c>: paged listing (25 per page) of the acting user's
/// own files, the files shared with them, or both.
/// </summary>
public sealed class FilesListTool : FileAccessToolBase
{
    /// <summary>Tool name.</summary>
    public const string ToolName = "files.list";

    /// <summary>Page size returned per call.</summary>
    public const int PageSize = 25;

    /// <summary>Initializes a new instance of <see cref="FilesListTool"/>.</summary>
    public FilesListTool(IDncModuleApi coreApi, IModuleUserAssertionAccessor? assertions, ILogger<FilesListTool> logger)
        : base(coreApi, assertions, logger)
    {
    }

    /// <inheritdoc />
    public override string Name => ToolName;

    /// <inheritdoc />
    public override string Description =>
        "Lists files and folders the user can access, 25 per page (own files, files shared with " +
        "the user — direct, team, group and folder-inherited shares — or both). Use it to find a " +
        "folder id or to browse the user's documents.";

    /// <inheritdoc />
    public override string ParametersJsonSchema => """
        {
          "type": "object",
          "properties": {
            "scope": {
              "type": "string",
              "enum": ["own", "shared", "visible"],
              "description": "own = the user's own files; shared = files shared with the user; visible = both (default)."
            },
            "folderId": {
              "type": "string",
              "description": "Folder node id to list. Omit to list the roots of the scope."
            },
            "page": {
              "type": "integer",
              "description": "One-based page number (25 items per page). Defaults to 1."
            }
          }
        }
        """;

    /// <inheritdoc />
    public override Task<AiToolResult> ExecuteAsync(Guid userId, JsonElement args, CancellationToken ct) =>
        RunGuardedAsync(userId, (_, token) => ExecuteCoreAsync(args, token), ct);

    private async Task<AiToolResult> ExecuteCoreAsync(JsonElement args, CancellationToken ct)
    {
        var scopeText = FileToolJson.TryGetString(args, "scope", out var scopeValue) ? scopeValue : null;
        if (!FileToolJson.IsValidScope(scopeText))
        {
            return AiToolResult.Error("INVALID_ARGUMENTS", "scope must be one of: own, shared, visible.");
        }

        string? folderId = null;
        if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("folderId", out var folderElement)
            && folderElement.ValueKind != JsonValueKind.Null)
        {
            if (folderElement.ValueKind != JsonValueKind.String
                || !Guid.TryParse(folderElement.GetString(), out var parsed))
            {
                return AiToolResult.Error("INVALID_ARGUMENTS", "folderId must be a node GUID.");
            }

            folderId = parsed.ToString();
        }

        var page = FileToolJson.TryGetInt(args, "page", out var requestedPage) ? requestedPage : 1;
        page = Math.Clamp(page, 1, 10_000);

        var scope = FileToolJson.ParseScope(scopeText);
        var nodes = await CoreApi.ListFilesAsync(folderId, page, PageSize, scope, ct);

        return new AiToolResult
        {
            Content = JsonSerializer.Serialize(new
            {
                scope = scope.ToString().ToLowerInvariant(),
                folderId,
                page,
                pageSize = PageSize,
                nodes = nodes.Select(FileToolJson.Node).ToArray(),
            }),
        };
    }
}

/// <summary>
/// <c>files.search(query, type?)</c>: bounded name search across the visible tree (own + shared),
/// metadata only, top 10 results.
/// </summary>
public sealed class FilesSearchTool : FileAccessToolBase
{
    /// <summary>Tool name.</summary>
    public const string ToolName = "files.search";

    /// <summary>Maximum results returned.</summary>
    public const int MaxResults = 10;

    /// <summary>Maximum folder listings spent on one search.</summary>
    public const int MaxFolderListings = 6;

    private const int FolderPageSize = 200;

    /// <summary>Initializes a new instance of <see cref="FilesSearchTool"/>.</summary>
    public FilesSearchTool(IDncModuleApi coreApi, IModuleUserAssertionAccessor? assertions, ILogger<FilesSearchTool> logger)
        : base(coreApi, assertions, logger)
    {
    }

    /// <inheritdoc />
    public override string Name => ToolName;

    /// <inheritdoc />
    public override string Description =>
        "Searches the names of files and folders the user can access (own and shared). " +
        "Returns metadata only (id, name, type, size), top 10. Use it to locate a file by name before files.read.";

    /// <inheritdoc />
    public override string ParametersJsonSchema => """
        {
          "type": "object",
          "properties": {
            "query": {
              "type": "string",
              "description": "Text to look for in file and folder names (case-insensitive)."
            },
            "type": {
              "type": "string",
              "enum": ["file", "folder"],
              "description": "Optional filter: only files or only folders."
            }
          },
          "required": ["query"]
        }
        """;

    /// <inheritdoc />
    public override Task<AiToolResult> ExecuteAsync(Guid userId, JsonElement args, CancellationToken ct) =>
        RunGuardedAsync(userId, (_, token) => ExecuteCoreAsync(args, token), ct);

    private async Task<AiToolResult> ExecuteCoreAsync(JsonElement args, CancellationToken ct)
    {
        if (!FileToolJson.TryGetString(args, "query", out var query) || string.IsNullOrWhiteSpace(query))
        {
            return AiToolResult.Error("INVALID_ARGUMENTS", "The 'query' string argument is required.");
        }

        query = query.Trim();
        if (query.Length > 200)
        {
            return AiToolResult.Error("INVALID_ARGUMENTS", "The query is limited to 200 characters.");
        }

        string? typeFilter = null;
        if (FileToolJson.TryGetString(args, "type", out var typeValue) && !string.IsNullOrWhiteSpace(typeValue))
        {
            typeFilter = typeValue.Trim().ToLowerInvariant();
            if (typeFilter is not ("file" or "folder"))
            {
                return AiToolResult.Error("INVALID_ARGUMENTS", "type must be 'file' or 'folder'.");
            }
        }

        var matches = new List<DncFileNode>(MaxResults);
        var queue = new Queue<string?>();
        queue.Enqueue(null);
        var listings = 0;

        while (queue.Count > 0 && matches.Count < MaxResults && listings < MaxFolderListings)
        {
            var folderId = queue.Dequeue();
            var nodes = await CoreApi.ListFilesAsync(folderId, 1, FolderPageSize, FileListScope.Visible, ct);
            listings++;

            foreach (var node in nodes)
            {
                if (node.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                    && (typeFilter is null || string.Equals(node.NodeType, typeFilter, StringComparison.OrdinalIgnoreCase)))
                {
                    matches.Add(node);
                    if (matches.Count >= MaxResults)
                    {
                        break;
                    }
                }

                if (string.Equals(node.NodeType, "Folder", StringComparison.OrdinalIgnoreCase)
                    && listings + queue.Count < MaxFolderListings)
                {
                    queue.Enqueue(node.Id);
                }
            }
        }

        return new AiToolResult
        {
            Content = JsonSerializer.Serialize(new
            {
                results = matches.Select(FileToolJson.Node).ToArray(),
                scannedFolders = listings,
                truncated = matches.Count >= MaxResults,
            }),
        };
    }
}

/// <summary><c>files.get_meta(fileId)</c>: metadata for one node the acting user can access.</summary>
public sealed class FilesGetMetaTool : FileAccessToolBase
{
    /// <summary>Tool name.</summary>
    public const string ToolName = "files.get_meta";

    /// <summary>Initializes a new instance of <see cref="FilesGetMetaTool"/>.</summary>
    public FilesGetMetaTool(IDncModuleApi coreApi, IModuleUserAssertionAccessor? assertions, ILogger<FilesGetMetaTool> logger)
        : base(coreApi, assertions, logger)
    {
    }

    /// <inheritdoc />
    public override string Name => ToolName;

    /// <inheritdoc />
    public override string Description =>
        "Gets the metadata (name, type, MIME type, size, parent, last update) for one file or folder the user can access.";

    /// <inheritdoc />
    public override string ParametersJsonSchema => """
        {
          "type": "object",
          "properties": {
            "fileId": {
              "type": "string",
              "description": "The file or folder node id (GUID)."
            }
          },
          "required": ["fileId"]
        }
        """;

    /// <inheritdoc />
    public override Task<AiToolResult> ExecuteAsync(Guid userId, JsonElement args, CancellationToken ct) =>
        RunGuardedAsync(userId, (_, token) => ExecuteCoreAsync(args, token), ct);

    private async Task<AiToolResult> ExecuteCoreAsync(JsonElement args, CancellationToken ct)
    {
        if (!FileToolJson.TryGetGuid(args, "fileId", out var fileId))
        {
            return AiToolResult.Error("INVALID_ARGUMENTS", "The 'fileId' must be a node GUID.");
        }

        var node = await CoreApi.GetNodeInfoAsync(fileId.ToString(), ct);
        if (node is null)
        {
            return AiToolResult.Error("NOT_FOUND", NotAvailableMessage);
        }

        return new AiToolResult { Content = JsonSerializer.Serialize(new { node = FileToolJson.Node(node) }) };
    }
}

/// <summary>
/// <c>files.read(fileId, offset?, length?)</c>: reads a plain-text document excerpt and wraps it in
/// a labelled untrusted <c>&lt;document&gt;</c> block.
/// </summary>
public sealed class FilesReadTool : FileAccessToolBase
{
    /// <summary>Tool name.</summary>
    public const string ToolName = "files.read";

    /// <summary>Maximum characters returned in one call.</summary>
    public const int MaxLengthChars = 32_000;

    /// <summary>
    /// Maximum bytes of a file that can be read. Only this leading prefix is kept from the
    /// download, so a larger file is refused up front instead of being downloaded in full.
    /// </summary>
    public const int MaxPrefixBytes = 4 * 1024 * 1024;

    private readonly IAiSettingsProvider _settings;

    /// <summary>Initializes a new instance of <see cref="FilesReadTool"/>.</summary>
    public FilesReadTool(
        IDncModuleApi coreApi,
        IModuleUserAssertionAccessor? assertions,
        IAiSettingsProvider settings,
        ILogger<FilesReadTool> logger)
        : base(coreApi, assertions, logger)
    {
        _settings = settings;
    }

    /// <inheritdoc />
    public override string Name => ToolName;

    /// <inheritdoc />
    public override string Description =>
        "Reads a plain-text document from the user's files (own or shared) and returns an excerpt " +
        "wrapped in <document untrusted=\"true\"> tags. Use it after files.list/files.search found a " +
        $"file id. {AiContextDefaults.FileExcerptMaxChars} characters by default, {MaxLengthChars} max per call, " +
        "files up to 4 MB; pass offset to read further.";

    /// <inheritdoc />
    public override string ParametersJsonSchema => """
        {
          "type": "object",
          "properties": {
            "fileId": {
              "type": "string",
              "description": "The file node id (GUID) to read."
            },
            "offset": {
              "type": "integer",
              "description": "Character offset to start reading from. Defaults to 0."
            },
            "length": {
              "type": "integer",
              "description": "Maximum characters to return (default 5000, max 32000)."
            }
          },
          "required": ["fileId"]
        }
        """;

    /// <inheritdoc />
    public override Task<AiToolResult> ExecuteAsync(Guid userId, JsonElement args, CancellationToken ct) =>
        RunGuardedAsync(userId, (_, token) => ExecuteCoreAsync(args, token), ct);

    private async Task<AiToolResult> ExecuteCoreAsync(JsonElement args, CancellationToken ct)
    {
        if (!FileToolJson.TryGetGuid(args, "fileId", out var fileId))
        {
            return AiToolResult.Error("INVALID_ARGUMENTS", "The 'fileId' must be a node GUID.");
        }

        int? requestedOffset = FileToolJson.TryGetInt(args, "offset", out var offsetValue) ? offsetValue : null;
        int? requestedLength = FileToolJson.TryGetInt(args, "length", out var lengthValue) ? lengthValue : null;
        if (requestedOffset is < 0)
        {
            return AiToolResult.Error("INVALID_ARGUMENTS", "offset must be >= 0.");
        }

        if (requestedLength is <= 0)
        {
            return AiToolResult.Error("INVALID_ARGUMENTS", "length must be > 0.");
        }

        var node = await CoreApi.GetNodeInfoAsync(fileId.ToString(), ct);
        if (node is null)
        {
            return AiToolResult.Error("NOT_FOUND", NotAvailableMessage);
        }

        if (!string.Equals(node.NodeType, "File", StringComparison.OrdinalIgnoreCase))
        {
            return AiToolResult.Error("NOT_A_FILE", "The id is a folder, not a file. Use files.list to see its children.");
        }

        if (node.Size > MaxPrefixBytes)
        {
            // Only the leading 4 MB prefix can be read, and the download would fetch the whole
            // file first, so anything larger is refused before it is downloaded.
            return AiToolResult.Error(
                "FILE_TOO_LARGE",
                $"The file is larger than {MaxPrefixBytes / (1024 * 1024)} MB; only the first " +
                $"{MaxPrefixBytes / (1024 * 1024)} MB of a plain-text file can be read.");
        }

        if (!FileTextContent.HasAllowedExtension(node.Name))
        {
            return AiToolResult.Error(
                "UNSUPPORTED_FILE_TYPE",
                "Only plain-text documents can be read. PDFs, archives, images, audio and video are not readable.");
        }

        await using var stream = await CoreApi.DownloadFileAsync(fileId.ToString(), ct);
        var (bytes, prefixTruncated) = await ReadPrefixAsync(stream, MaxPrefixBytes, ct);

        if (bytes.Length > 0
            && FileTextContent.LooksBinary(bytes.AsSpan(0, Math.Min(bytes.Length, FileTextContent.SampleBytes))))
        {
            return AiToolResult.Error(
                "UNSUPPORTED_FILE_TYPE",
                "Only plain-text documents can be read. This file contains binary content.");
        }

        var text = FileTextContent.StripControlCharacters(FileTextContent.Decode(bytes));

        var defaultLength = await _settings.GetFileExcerptMaxCharsAsync(ct);
        if (defaultLength <= 0)
        {
            defaultLength = AiContextDefaults.FileExcerptMaxChars;
        }

        var requestedStart = requestedOffset ?? 0;
        if (requestedStart > 0 && requestedStart >= text.Length)
        {
            return AiToolResult.Error(
                "OFFSET_OUT_OF_RANGE",
                prefixTruncated
                    ? "The offset is beyond the 4 MB readable limit of this file."
                    : $"The offset is beyond the end of the file ({text.Length} characters).");
        }

        var length = Math.Clamp(requestedLength ?? defaultLength, 1, MaxLengthChars);
        var offset = Math.Clamp(requestedStart, 0, text.Length);
        var take = Math.Min(length, text.Length - offset);
        var excerpt = text.Substring(offset, take);
        var end = offset + take;

        var name = SecurityElement.Escape(node.Name) ?? string.Empty;
        var content = $"<document file_id=\"{node.Id}\" name=\"{name}\" untrusted=\"true\">\n{excerpt}\n</document>";

        if (end < text.Length)
        {
            // When the 4 MB prefix was cut short the real size is unknown: never state the
            // prefix length as the file length.
            var totalDescription = prefixTruncated
                ? $"at least {text.Length}"
                : text.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
            content += $"\n(Showing characters {offset}-{end} of {totalDescription}. Call files.read with offset={end} for more.)";
        }
        else if (prefixTruncated)
        {
            content += "\n(Read limited to the first 4 MB of this file.)";
        }

        return new AiToolResult { Content = content };
    }

    private static async Task<(byte[] Bytes, bool Truncated)> ReadPrefixAsync(
        Stream stream, int maxBytes, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[64 * 1024];
        var truncated = false;
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            var remaining = maxBytes - (int)buffer.Length;
            if (remaining <= 0)
            {
                truncated = true;
                break;
            }

            var take = Math.Min(read, remaining);
            buffer.Write(chunk, 0, take);
            if (take < read)
            {
                truncated = true;
                break;
            }
        }

        return (buffer.ToArray(), truncated);
    }
}
