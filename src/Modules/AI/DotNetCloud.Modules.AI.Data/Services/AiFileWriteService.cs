using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DotNetCloud.Core;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Modules.AI.Data.Services.Tools;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Api;
using Microsoft.Extensions.Logging;
using IAuditLogger = DotNetCloud.Core.Capabilities.IAuditLogger;
using AuditEntry = DotNetCloud.Core.Capabilities.AuditEntry;
using AuditAction = DotNetCloud.Core.Capabilities.AuditAction;

namespace DotNetCloud.Modules.AI.Data.Services;

/// <summary>
/// Prepares and executes the AI file write operations: create, append and update. Preparation
/// resolves the target and builds the exact payload the confirmation stores; execution uploads it
/// through the core <c>UploadFile</c> RPC (a same-name upload becomes a new version) and writes
/// one audit row.
/// </summary>
public sealed class AiFileWriteService
{
    private const int ListPageSize = 500;
    private const int MaxListPages = 4;
    private const int HeaderProbeBytes = 1024;

    private readonly IDncModuleApi _moduleApi;
    private readonly IAuditLogger _auditLogger;
    private readonly ILogger<AiFileWriteService> _logger;

    /// <summary>Initializes a new <see cref="AiFileWriteService"/>.</summary>
    public AiFileWriteService(
        IDncModuleApi moduleApi,
        IAuditLogger auditLogger,
        ILogger<AiFileWriteService> logger)
    {
        ArgumentNullException.ThrowIfNull(moduleApi);
        ArgumentNullException.ThrowIfNull(auditLogger);
        ArgumentNullException.ThrowIfNull(logger);

        _moduleApi = moduleApi;
        _auditLogger = auditLogger;
        _logger = logger;
    }

    /// <summary>Validates and resolves a <c>files.create</c> proposal.</summary>
    public async Task<AiFileWriteProposal> PrepareCreateAsync(
        Guid? parentId,
        string? name,
        string? contentType,
        string? content,
        CancellationToken cancellationToken = default)
    {
        var fileName = ValidateFileName(name);
        var suppliedContentType = string.IsNullOrWhiteSpace(contentType) ? null : contentType.Trim();
        if (!AiFileText.IsTextFile(fileName, suppliedContentType ?? "application/octet-stream", ReadOnlySpan<byte>.Empty))
        {
            throw new AiFileWriteValidationException(AiFileWriteDefaults.BinaryFileMessage);
        }

        if (content is null)
        {
            throw new AiFileWriteValidationException("content is required.");
        }

        var bytes = Encoding.UTF8.GetByteCount(content);
        if (bytes > AiFileWriteDefaults.MaxWriteBytes)
        {
            throw new AiFileWriteValidationException(AiFileWriteDefaults.PayloadTooLargeMessage);
        }

        if (parentId is { } folderId)
        {
            var folder = await _moduleApi.GetNodeInfoAsync(folderId.ToString("D"), cancellationToken);
            if (folder is null)
            {
                throw new AiFileWriteValidationException("The target folder was not found.");
            }

            if (!string.Equals(folder.NodeType, "Folder", StringComparison.OrdinalIgnoreCase))
            {
                throw new AiFileWriteValidationException("The parentId must be a folder.");
            }
        }

        if (await FindExistingFileAsync(parentId, fileName, cancellationToken) is not null)
        {
            throw new AiFileWriteValidationException(
                $"A file named '{fileName}' already exists in that folder. Use files.append or files.update instead.");
        }

        var effectiveContentType = NormalizeContentType(suppliedContentType ?? DefaultContentType(fileName));
        var summary = BuildSummary($"Create {fileName}", bytes, content);
        return new AiFileWriteProposal
        {
            Action = AiFileWriteActions.Create,
            ParentId = parentId,
            FileName = fileName,
            ContentType = effectiveContentType,
            Payload = content,
            Summary = summary
        };
    }

    /// <summary>Validates and resolves a <c>files.append</c> proposal.</summary>
    public async Task<AiFileWriteProposal> PrepareAppendAsync(
        Guid fileId,
        string? text,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(text))
        {
            throw new AiFileWriteValidationException("text is required.");
        }

        if (text.Length > AiFileWriteDefaults.MaxAppendChars)
        {
            throw new AiFileWriteValidationException(AiFileWriteDefaults.TextTooLongMessage);
        }

        var textBytes = Encoding.UTF8.GetByteCount(text);
        if (textBytes > AiFileWriteDefaults.MaxWriteBytes)
        {
            throw new AiFileWriteValidationException(AiFileWriteDefaults.PayloadTooLargeMessage);
        }

        var node = await GetTargetFileAsync(fileId, cancellationToken);
        var current = await ReadTextAsync(node, cancellationToken);
        var payload = current + text;
        var bytes = Encoding.UTF8.GetByteCount(payload);
        if (bytes > AiFileWriteDefaults.MaxRewriteBytes)
        {
            throw new AiFileWriteValidationException(AiFileWriteDefaults.FileTooLargeMessage);
        }

        var summary = BuildSummary(
            $"Append {text.Length.ToString("N0", CultureInfo.InvariantCulture)} character(s) to {node.Name}",
            bytes,
            text);
        return new AiFileWriteProposal
        {
            Action = AiFileWriteActions.Append,
            ParentId = ParseParentId(node.ParentId),
            NodeId = fileId,
            FileName = node.Name,
            ContentType = NormalizeContentType(string.IsNullOrWhiteSpace(node.MimeType) ? DefaultContentType(node.Name) : node.MimeType),
            Payload = payload,
            Summary = summary
        };
    }

    /// <summary>Validates and resolves a <c>files.update</c> proposal.</summary>
    public async Task<AiFileWriteProposal> PrepareUpdateAsync(
        Guid fileId,
        string? find,
        string? replace,
        bool replaceAll,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(find))
        {
            throw new AiFileWriteValidationException("find is required.");
        }

        if (replace is null)
        {
            throw new AiFileWriteValidationException("replace is required.");
        }

        if (find.Length > AiFileWriteDefaults.MaxAppendChars
            || replace.Length > AiFileWriteDefaults.MaxAppendChars)
        {
            throw new AiFileWriteValidationException(AiFileWriteDefaults.TextTooLongMessage);
        }

        if (Encoding.UTF8.GetByteCount(replace) > AiFileWriteDefaults.MaxWriteBytes)
        {
            throw new AiFileWriteValidationException(AiFileWriteDefaults.PayloadTooLargeMessage);
        }

        var node = await GetTargetFileAsync(fileId, cancellationToken);
        var current = await ReadTextAsync(node, cancellationToken);

        var first = current.IndexOf(find, StringComparison.Ordinal);
        if (first < 0)
        {
            throw new AiFileWriteValidationException("The text to replace was not found in the file.");
        }

        int count;
        string payload;
        if (replaceAll)
        {
            count = CountOccurrences(current, find);
            payload = current.Replace(find, replace, StringComparison.Ordinal);
        }
        else
        {
            if (current.IndexOf(find, first + find.Length, StringComparison.Ordinal) >= 0)
            {
                throw new AiFileWriteValidationException(
                    "The text to replace occurs more than once. Provide more surrounding text or set replaceAll=true.");
            }

            count = 1;
            payload = string.Concat(current.AsSpan(0, first), replace, current.AsSpan(first + find.Length));
        }

        var bytes = Encoding.UTF8.GetByteCount(payload);
        if (bytes > AiFileWriteDefaults.MaxRewriteBytes)
        {
            throw new AiFileWriteValidationException(AiFileWriteDefaults.FileTooLargeMessage);
        }

        var summary = BuildSummary(
            $"Replace {count.ToString("N0", CultureInfo.InvariantCulture)} occurrence(s) in {node.Name}",
            bytes,
            replace);
        return new AiFileWriteProposal
        {
            Action = AiFileWriteActions.Update,
            ParentId = ParseParentId(node.ParentId),
            NodeId = fileId,
            FileName = node.Name,
            ContentType = NormalizeContentType(string.IsNullOrWhiteSpace(node.MimeType) ? DefaultContentType(node.Name) : node.MimeType),
            Payload = payload,
            Summary = summary
        };
    }

    /// <summary>
    /// Uploads the stored proposal. A same-name upload is a new version of the existing node;
    /// otherwise the Files module creates a new node in the target folder.
    /// </summary>
    public async Task<AiFileWriteResult> ExecuteAsync(
        AiFileWriteProposal proposal,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(proposal);

        var bytes = Encoding.UTF8.GetBytes(proposal.Payload);
        await using var stream = new MemoryStream(bytes, writable: false);
        var node = await _moduleApi.UploadFileAsync(
            proposal.ParentId?.ToString("D"),
            proposal.FileName,
            proposal.ContentType,
            stream,
            bytes.Length,
            cancellationToken);

        var nodeId = Guid.TryParse(node.Id, out var parsedId) ? parsedId : Guid.Empty;
        return new AiFileWriteResult(nodeId, node.Name, node.Size, bytes.Length);
    }

    /// <summary>Writes the audit row for an executed write (or a refusal).</summary>
    public async Task AuditAsync(
        CallerContext caller,
        Guid conversationId,
        string toolCallId,
        string action,
        Guid entityId,
        long bytes,
        bool succeeded,
        string? detail,
        CancellationToken cancellationToken)
    {
        try
        {
            var safeAction = LogSanitizer.Sanitize(
                AiFileWriteActions.IsValid(action) ? action : "unknown");
            var safeToolCall = LogSanitizer.Sanitize(string.IsNullOrWhiteSpace(toolCallId) ? "-" : toolCallId);
            var safeDetail = string.IsNullOrWhiteSpace(detail)
                ? string.Empty
                : $"; detail={LogSanitizer.Sanitize(detail)}";

            await _auditLogger.LogAsync(new AuditEntry
            {
                Caller = caller,
                ModuleId = AiFileWriteDefaults.ModuleId,
                Action = action == AiFileWriteActions.Create && succeeded
                    ? AuditAction.Create
                    : AuditAction.Update,
                EntityType = "FileNode",
                EntityId = entityId,
                Description =
                    $"ai-tool:files.{safeAction}:conversation={conversationId:D}:file={entityId:D}:" +
                    $"bytes={bytes.ToString(CultureInfo.InvariantCulture)}:" +
                    $"outcome={(succeeded ? "succeeded" : "failed")}:toolCall={safeToolCall}{safeDetail}"
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("AI file write audit failed with {ExceptionType}", ex.GetType().Name);
        }
    }

    /// <summary>Computes the SHA-256 hex digest of a proposal payload.</summary>
    public static string ComputePayloadHash(string payload)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(payload ?? string.Empty)));

    private async Task<DncFileNode> GetTargetFileAsync(Guid fileId, CancellationToken cancellationToken)
    {
        var node = await _moduleApi.GetNodeInfoAsync(fileId.ToString("D"), cancellationToken);
        if (node is null)
        {
            throw new AiFileNotAccessibleException();
        }

        if (!string.Equals(node.NodeType, "File", StringComparison.OrdinalIgnoreCase))
        {
            throw new AiFileWriteValidationException("Only files can be written.");
        }

        return node;
    }

    private async Task<string> ReadTextAsync(DncFileNode node, CancellationToken cancellationToken)
    {
        if (node.Size > AiFileWriteDefaults.MaxRewriteBytes)
        {
            throw new AiFileWriteValidationException(AiFileWriteDefaults.FileTooLargeMessage);
        }

        if (!AiFileText.IsTextFile(node.Name, node.MimeType, ReadOnlySpan<byte>.Empty))
        {
            throw new AiFileWriteValidationException(AiFileWriteDefaults.BinaryFileMessage);
        }

        await using var stream = await _moduleApi.DownloadFileAsync(node.Id, cancellationToken);

        if (stream.CanSeek && stream.Length > AiFileWriteDefaults.MaxRewriteBytes)
        {
            throw new AiFileWriteValidationException(AiFileWriteDefaults.FileTooLargeMessage);
        }

        var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk.AsMemory(), cancellationToken)) > 0)
        {
            if (buffer.Length + read > AiFileWriteDefaults.MaxRewriteBytes)
            {
                throw new AiFileWriteValidationException(AiFileWriteDefaults.FileTooLargeMessage);
            }

            buffer.Write(chunk, 0, read);
        }

        var bytes = buffer.ToArray();
        var probeLength = Math.Min(HeaderProbeBytes, bytes.Length);
        if (!AiFileText.IsTextFile(node.Name, node.MimeType, bytes.AsSpan(0, probeLength)))
        {
            throw new AiFileWriteValidationException(AiFileWriteDefaults.BinaryFileMessage);
        }

        return AiFileText.Decode(bytes);
    }

    private async Task<DncFileNode?> FindExistingFileAsync(
        Guid? parentId,
        string fileName,
        CancellationToken cancellationToken)
    {
        var parent = parentId?.ToString("D");
        for (var page = 1; page <= MaxListPages; page++)
        {
            var batch = await _moduleApi.ListFilesAsync(
                parent,
                page,
                ListPageSize,
                FileListScopes.Own,
                cancellationToken);

            if (batch is not { Count: > 0 })
            {
                return null;
            }

            var match = batch.FirstOrDefault(node =>
                string.Equals(node.NodeType, "File", StringComparison.OrdinalIgnoreCase)
                && string.Equals(node.Name, fileName, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }

            if (batch.Count < ListPageSize)
            {
                return null;
            }
        }

        return null;
    }

    private static string ValidateFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new AiFileWriteValidationException("name is required.");
        }

        var trimmed = name.Trim();
        if (trimmed is "." or ".."
            || trimmed.Contains('/')
            || trimmed.Contains('\\')
            || trimmed.Contains('\0')
            || trimmed.Any(char.IsControl))
        {
            throw new AiFileWriteValidationException("name must be a single file name without path separators.");
        }

        if (trimmed.Length > 255)
        {
            throw new AiFileWriteValidationException("name must not exceed 255 characters.");
        }

        return trimmed;
    }

    private static string NormalizeContentType(string contentType)
    {
        var cleaned = new string((contentType ?? string.Empty)
            .Trim()
            .Where(character => !char.IsControl(character))
            .ToArray());

        if (cleaned.Length == 0)
        {
            return "text/plain";
        }

        return cleaned.Length <= 128 ? cleaned : cleaned[..128];
    }

    private static string DefaultContentType(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".md" or ".markdown" => "text/markdown",
        ".json" => "application/json",
        ".csv" => "text/csv",
        ".tsv" => "text/tab-separated-values",
        ".html" or ".htm" => "text/html",
        ".css" => "text/css",
        ".js" or ".mjs" or ".cjs" => "text/javascript",
        ".xml" => "application/xml",
        ".yaml" or ".yml" => "application/yaml",
        ".log" => "text/plain",
        _ => "text/plain"
    };

    private static int CountOccurrences(string text, string find)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(find, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += find.Length;
        }

        return count;
    }

    private static Guid? ParseParentId(string? parentId)
        => Guid.TryParse(parentId, out var parsed) && parsed != Guid.Empty ? parsed : null;

    private static string BuildSummary(string prefix, int bytes, string previewSource)
    {
        var preview = previewSource.Length > AiFileWriteDefaults.PreviewChars
            ? previewSource[..AiFileWriteDefaults.PreviewChars]
            : previewSource;
        preview = preview.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

        var summary = string.Create(
            CultureInfo.InvariantCulture,
            $"{prefix} ({bytes:N0} bytes)");
        if (preview.Length > 0)
        {
            summary += $" — \"{preview}\"";
        }

        return summary.Length <= 500 ? summary : summary[..500];
    }
}

/// <summary>The stored node outcome of an executed write.</summary>
/// <param name="NodeId">The written node id.</param>
/// <param name="Name">The stored file name.</param>
/// <param name="Size">The stored file size in bytes.</param>
/// <param name="BytesUploaded">The number of content bytes uploaded.</param>
public sealed record AiFileWriteResult(Guid NodeId, string Name, long Size, long BytesUploaded);

/// <summary>A caller-safe validation failure raised while preparing or executing a write.</summary>
internal sealed class AiFileWriteValidationException : Exception
{
    /// <summary>Initializes a new <see cref="AiFileWriteValidationException"/>.</summary>
    public AiFileWriteValidationException(string message) : base(message)
    {
    }
}
