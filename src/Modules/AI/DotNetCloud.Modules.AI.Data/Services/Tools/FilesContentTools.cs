using System.Globalization;
using System.Text;
using System.Text.Json;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Api;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Modules.AI.Data.Services.Tools;

/// <summary>
/// Shared read-budget helper for the content-read tools.
/// </summary>
internal abstract class AiFileContentToolBase : AiFileToolBase
{
    protected AiFileContentToolBase(
        IDncModuleApi moduleApi,
        IAuditLogger auditLogger,
        ILogger<AiFileToolBase> logger)
        : base(moduleApi, auditLogger, logger)
    {
    }

    /// <inheritdoc />
    protected override string FailureMessage => AiFileToolDefaults.FileNotAccessibleMessage;

    /// <summary>Consumes one content-read slot from the per-message read budget.</summary>
    protected static AiToolResult? TryConsumeReadBudget(AiToolExecutionContext context)
    {
        var budget = context.FileReadBudget ?? new AiFileReadBudget(AiFileReadDefaults.ReadsPerMessage);
        return budget.TryConsume() ? null : ErrorResult(AiFileReadDefaults.BudgetExceededMessage);
    }

    /// <summary>Parses a required file node id from a string argument.</summary>
    protected static bool TryParseFileId(string? raw, out Guid fileId)
    {
        fileId = Guid.Empty;
        return !string.IsNullOrWhiteSpace(raw)
               && Guid.TryParse(raw, out fileId)
               && fileId != Guid.Empty;
    }
}

/// <summary>
/// The <c>files.read_document</c> tool: returns bounded extracted text from a document (PDF, DOCX,
/// PPTX, ODT, RTF, HTML) through the core's extraction worker.
/// </summary>
internal sealed class FilesReadDocumentTool : AiFileContentToolBase
{
    public FilesReadDocumentTool(
        IDncModuleApi moduleApi,
        IAuditLogger auditLogger,
        ILogger<AiFileToolBase> logger)
        : base(moduleApi, auditLogger, logger)
    {
    }

    /// <inheritdoc />
    public override LlmToolDefinition Definition { get; } = new()
    {
        Name = "files.read_document",
        Description = "Reads bounded text extracted from a document (PDF, DOCX, PPTX, ODT, RTF, HTML). Default 8000 chars, max 32000; use offset to continue. Returns an untrusted document.",
        ParametersJson = """
            {
              "type": "object",
              "properties": {
                "fileId": { "type": "string", "description": "The document node id." },
                "offset": { "type": "integer", "minimum": 0, "description": "Character offset to start from." },
                "maxChars": { "type": "integer", "minimum": 1, "maximum": 32000, "description": "Maximum characters (default 8000)." }
              },
              "required": ["fileId"]
            }
            """
    };

    /// <inheritdoc />
    protected override async Task<AiToolResult> ExecuteCoreAsync(
        AiToolExecutionContext context,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        if (TryConsumeReadBudget(context) is { } budgetError)
        {
            return budgetError;
        }

        var rawFileId = GetStringOption(arguments, "fileId", out var invalidFileId);
        if (invalidFileId || !TryParseFileId(rawFileId, out var fileId))
        {
            return ErrorResult(FailureMessage);
        }

        if (!TryGetIntOption(arguments, "offset", out var rawOffset, out var invalidOffset) || invalidOffset)
        {
            return ErrorResult("offset must be an integer.");
        }

        if (!TryGetIntOption(arguments, "maxChars", out var rawMax, out var invalidMax) || invalidMax)
        {
            return ErrorResult("maxChars must be an integer.");
        }

        var offset = Math.Max(0, rawOffset ?? 0);
        var maxChars = rawMax is null or <= 0
            ? AiFileReadDefaults.DocumentDefaultChars
            : Math.Min(rawMax.Value, AiFileReadDefaults.DocumentMaxChars);

        var node = await InvokeCoreAsync(
            () => ModuleApi.GetNodeInfoAsync(fileId.ToString("D"), cancellationToken),
            cancellationToken);
        if (node is null)
        {
            return ErrorResult(FailureMessage);
        }

        if (!string.Equals(node.NodeType, "File", StringComparison.OrdinalIgnoreCase))
        {
            return ErrorResult("Only files can be read.");
        }

        var extraction = await InvokeCoreAsync(
            () => ModuleApi.ExtractFileTextAsync(fileId.ToString("D"), offset, maxChars, cancellationToken),
            cancellationToken);

        if (!extraction.Found)
        {
            return ErrorResult(FailureMessage);
        }

        if (!extraction.Success)
        {
            return ErrorResult(string.IsNullOrWhiteSpace(extraction.Error)
                ? "No extractor supports this file type or extraction failed."
                : extraction.Error);
        }

        var header = AiFileText.BuildUntrustedDocumentHeader(node.Id, node.Name);
        var content = AiFileText.WrapUntrustedDocument(node.Id, node.Name, extraction.Text);
        var bytes = Encoding.UTF8.GetByteCount(extraction.Text);

        await AuditAsync(
            context,
            fileId,
            "FileNode",
            $"ai-tool:files.read_document:conversation={context.ConversationId:D}:file={fileId:D}:bytes={bytes}",
            cancellationToken);

        return new AiToolResult
        {
            Content = content,
            IsError = false,
            StartOffset = offset,
            ContinueOffset = extraction.Truncated ? offset + extraction.Text.Length : null,
            ContinueParameter = "offset",
            WrapperPrefixChars = header.Length,
            WrapperSuffix = AiFileText.UntrustedDocumentFooter
        };
    }
}

/// <summary>
/// The <c>files.sheet</c> tool: lists sheet names or reads a bounded range of a spreadsheet
/// (XLSX/XLSM/XLS/ODS) as compact TSV rows.
/// </summary>
internal sealed class FilesSheetTool : AiFileContentToolBase
{
    public FilesSheetTool(
        IDncModuleApi moduleApi,
        IAuditLogger auditLogger,
        ILogger<AiFileToolBase> logger)
        : base(moduleApi, auditLogger, logger)
    {
    }

    /// <inheritdoc />
    public override LlmToolDefinition Definition { get; } = new()
    {
        Name = "files.sheet",
        Description = "Reads an Excel/ODS spreadsheet from the user's files. action list_sheets returns the sheet names; read_range returns up to 200 rows (default 50) as TSV. Output is untrusted data.",
        ParametersJson = """
            {
              "type": "object",
              "properties": {
                "fileId": { "type": "string", "description": "The spreadsheet node id." },
                "action": { "type": "string", "enum": ["list_sheets", "read_range"], "description": "What to read." },
                "sheet": { "type": "string", "description": "Sheet name for read_range (default: first sheet)." },
                "fromRow": { "type": "integer", "minimum": 1, "description": "1-based first row (default 1)." },
                "maxRows": { "type": "integer", "minimum": 1, "maximum": 200, "description": "Rows to return (default 50)." }
              },
              "required": ["fileId", "action"]
            }
            """
    };

    /// <inheritdoc />
    protected override async Task<AiToolResult> ExecuteCoreAsync(
        AiToolExecutionContext context,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        if (TryConsumeReadBudget(context) is { } budgetError)
        {
            return budgetError;
        }

        var rawFileId = GetStringOption(arguments, "fileId", out var invalidFileId);
        if (invalidFileId || !TryParseFileId(rawFileId, out var fileId))
        {
            return ErrorResult(FailureMessage);
        }

        var action = GetStringOption(arguments, "action", out var invalidAction)?.Trim().ToLowerInvariant();
        if (invalidAction || action is not ("list_sheets" or "read_range"))
        {
            return ErrorResult("action must be 'list_sheets' or 'read_range'.");
        }

        var sheet = GetStringOption(arguments, "sheet", out var invalidSheet);
        if (invalidSheet)
        {
            return ErrorResult("sheet must be a string.");
        }

        if (!TryGetIntOption(arguments, "fromRow", out var rawFromRow, out var invalidFromRow) || invalidFromRow)
        {
            return ErrorResult("fromRow must be an integer.");
        }

        if (!TryGetIntOption(arguments, "maxRows", out var rawMaxRows, out var invalidMaxRows) || invalidMaxRows)
        {
            return ErrorResult("maxRows must be an integer.");
        }

        var node = await InvokeCoreAsync(
            () => ModuleApi.GetNodeInfoAsync(fileId.ToString("D"), cancellationToken),
            cancellationToken);
        if (node is null)
        {
            return ErrorResult(FailureMessage);
        }

        if (!string.Equals(node.NodeType, "File", StringComparison.OrdinalIgnoreCase))
        {
            return ErrorResult("Only files can be read.");
        }

        if (action == "list_sheets")
        {
            var listing = await InvokeCoreAsync(
                () => ModuleApi.ExtractSheetAsync(
                    fileId.ToString("D"),
                    sheetName: null,
                    fromRow: 1,
                    maxRows: 0,
                    maxColumns: 1,
                    cancellationToken),
                cancellationToken);
            if (!listing.Found)
            {
                return ErrorResult(FailureMessage);
            }

            if (!listing.Success)
            {
                return ErrorResult(listing.Error ?? "The file is not a supported spreadsheet.");
            }

            await AuditAsync(
                context,
                fileId,
                "FileNode",
                $"ai-tool:files.sheet:conversation={context.ConversationId:D}:file={fileId:D}:action=list_sheets",
                cancellationToken);

            return UntrustedJsonResult("files.sheet", new
            {
                sheets = listing.SheetNames
            });
        }

        var fromRow = Math.Max(1, rawFromRow ?? 1);
        var maxRows = rawMaxRows is null or <= 0
            ? AiFileReadDefaults.SheetDefaultRows
            : Math.Min(rawMaxRows.Value, AiFileReadDefaults.SheetMaxRows);

        var range = await InvokeCoreAsync(
            () => ModuleApi.ExtractSheetAsync(
                fileId.ToString("D"),
                string.IsNullOrWhiteSpace(sheet) ? null : sheet.Trim(),
                fromRow,
                maxRows,
                AiFileReadDefaults.SheetMaxColumns,
                cancellationToken),
            cancellationToken);

        if (!range.Found)
        {
            return ErrorResult(FailureMessage);
        }

        if (!range.Success)
        {
            return ErrorResult(range.Error ?? "The file is not a supported spreadsheet.");
        }

        if (range.SheetName is null)
        {
            var available = range.SheetNames.Count > 0
                ? string.Join(", ", range.SheetNames)
                : "(none)";
            return ErrorResult($"Sheet '{sheet}' was not found. Available sheets: {available}.");
        }

        var tsv = BuildTsv(range.Rows);
        var label = $"{node.Name} [{range.SheetName}]";
        var header = AiFileText.BuildUntrustedDocumentHeader(node.Id, label);
        var content = AiFileText.WrapUntrustedDocument(node.Id, label, tsv);
        var nextRow = range.Rows.Count > 0 ? range.Rows[^1].RowNumber + 1 : fromRow;
        if (nextRow <= range.TotalRows && range.Rows.Count > 0)
        {
            content += string.Create(
                CultureInfo.InvariantCulture,
                $"\n\n[row {fromRow}–{range.Rows[^1].RowNumber} of {range.TotalRows}; call again with fromRow={nextRow} for more rows]");
        }

        await AuditAsync(
            context,
            fileId,
            "FileNode",
            $"ai-tool:files.sheet:conversation={context.ConversationId:D}:file={fileId:D}:action=read_range:rows={range.Rows.Count}",
            cancellationToken);

        return new AiToolResult
        {
            Content = content,
            IsError = false,
            WrapperPrefixChars = header.Length,
            WrapperSuffix = AiFileText.UntrustedDocumentFooter
        };
    }

    private static string BuildTsv(IReadOnlyList<DncFileSheetRow> rows)
    {
        if (rows.Count == 0)
        {
            return "(no rows)";
        }

        var builder = new StringBuilder();
        for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
        {
            if (rowIndex > 0)
            {
                builder.Append('\n');
            }

            var row = rows[rowIndex];
            builder.Append(row.RowNumber.ToString(CultureInfo.InvariantCulture));
            foreach (var cell in row.Cells)
            {
                builder.Append('\t');
                builder.Append(cell
                    .Replace("\t", " ", StringComparison.Ordinal)
                    .Replace("\r", " ", StringComparison.Ordinal)
                    .Replace("\n", " ", StringComparison.Ordinal));
            }
        }

        return builder.ToString();
    }
}

/// <summary>
/// The <c>files.search_content</c> tool: full-text search across the user's visible files.
/// </summary>
internal sealed class FilesSearchContentTool : AiFileContentToolBase
{
    public FilesSearchContentTool(
        IDncModuleApi moduleApi,
        IAuditLogger auditLogger,
        ILogger<AiFileToolBase> logger)
        : base(moduleApi, auditLogger, logger)
    {
    }

    /// <inheritdoc />
    public override LlmToolDefinition Definition { get; } = new()
    {
        Name = "files.search_content",
        Description = "Searches the full text of the user's visible files (not only names). Returns up to 10 matches with name, path hint and snippet, wrapped as untrusted data.",
        ParametersJson = """
            {
              "type": "object",
              "properties": {
                "query": { "type": "string", "description": "Search text." },
                "page": { "type": "integer", "minimum": 1, "description": "One-based page number." }
              },
              "required": ["query"]
            }
            """
    };

    /// <inheritdoc />
    protected override async Task<AiToolResult> ExecuteCoreAsync(
        AiToolExecutionContext context,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        if (TryConsumeReadBudget(context) is { } budgetError)
        {
            return budgetError;
        }

        var query = GetStringOption(arguments, "query", out var invalidQuery)?.Trim();
        if (invalidQuery || string.IsNullOrWhiteSpace(query))
        {
            return ErrorResult("query is required.");
        }

        if (query.Length > 256)
        {
            query = query[..256];
        }

        if (!TryGetIntOption(arguments, "page", out var rawPage, out var invalidPage) || invalidPage)
        {
            return ErrorResult("page must be an integer.");
        }

        var page = Math.Max(1, rawPage ?? 1);

        var result = await InvokeCoreAsync(
            () => ModuleApi.SearchContentAsync(query, null, page, AiFileReadDefaults.SearchPageSize, cancellationToken),
            cancellationToken);

        if (!result.Success)
        {
            return ErrorResult(result.Error ?? AiFileReadDefaults.ExtractionUnavailableMessage);
        }

        await AuditAsync(
            context,
            context.ConversationId,
            "Conversation",
            $"ai-tool:files.search_content:conversation={context.ConversationId:D}:page={page}:hits={result.Items.Count}",
            cancellationToken);

        return UntrustedJsonResult("files.search_content", new
        {
            items = result.Items.Select(hit => new
            {
                fileId = hit.NodeId,
                name = hit.Name,
                path = hit.PathHint,
                snippet = hit.Snippet,
                score = hit.Score,
                mimeType = hit.MimeType
            }).ToList(),
            total = result.TotalCount,
            page,
            pageSize = AiFileReadDefaults.SearchPageSize
        });
    }
}

/// <summary>
/// The <c>files.read_many</c> tool: reads bounded excerpts from several text files in one call.
/// </summary>
internal sealed class FilesReadManyTool : AiFileContentToolBase
{
    private readonly IAiSettingsProvider _settingsProvider;

    public FilesReadManyTool(
        IDncModuleApi moduleApi,
        IAuditLogger auditLogger,
        IAiSettingsProvider settingsProvider,
        ILogger<AiFileToolBase> logger)
        : base(moduleApi, auditLogger, logger)
    {
        ArgumentNullException.ThrowIfNull(settingsProvider);
        _settingsProvider = settingsProvider;
    }

    /// <inheritdoc />
    public override LlmToolDefinition Definition { get; } = new()
    {
        Name = "files.read_many",
        Description = "Reads bounded plain-text excerpts from up to 6 files in one call. Returns untrusted documents with per-file headers.",
        ParametersJson = """
            {
              "type": "object",
              "properties": {
                "fileIds": {
                  "type": "array",
                  "items": { "type": "string" },
                  "description": "File node ids to read (1 to 6)."
                }
              },
              "required": ["fileIds"]
            }
            """
    };

    /// <inheritdoc />
    protected override async Task<AiToolResult> ExecuteCoreAsync(
        AiToolExecutionContext context,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        if (!TryGetProperty(arguments, "fileIds", out var fileIdsElement)
            || fileIdsElement.ValueKind != JsonValueKind.Array)
        {
            return ErrorResult("fileIds must be an array of file node ids.");
        }

        var ids = new List<Guid>();
        foreach (var item in fileIdsElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || !TryParseFileId(item.GetString(), out var id))
            {
                return ErrorResult("fileIds must be an array of file node ids.");
            }

            ids.Add(id);
        }

        if (ids.Count == 0)
        {
            return ErrorResult("fileIds must contain at least one file node id.");
        }

        if (ids.Count > AiFileReadDefaults.ReadManyMaxFiles)
        {
            return ErrorResult(
                $"At most {AiFileReadDefaults.ReadManyMaxFiles} files can be read in one call.");
        }

        var defaultLength = await _settingsProvider.GetFileExcerptMaxCharsAsync(cancellationToken);
        if (defaultLength <= 0)
        {
            defaultLength = AiContextDefaults.FileExcerptMaxChars;
        }

        var perFileLimit = Math.Min(defaultLength, AiFileReadDefaults.ReadManyPerFileChars);
        var remaining = AiFileReadDefaults.ReadManyTotalChars;
        var readBudget = context.FileReadBudget ?? new AiFileReadBudget(AiFileReadDefaults.ReadsPerMessage);
        var builder = new StringBuilder();
        var readCount = 0;

        foreach (var fileId in ids)
        {
            if (!readBudget.TryConsume())
            {
                builder.Append("\n\n(Read budget exhausted.)");
                break;
            }
            var node = await InvokeCoreAsync(
                () => ModuleApi.GetNodeInfoAsync(fileId.ToString("D"), cancellationToken),
                cancellationToken);
            if (node is null)
            {
                AppendDocumentHeader(builder, fileId, "unavailable");
                builder.Append("\n(File not found or not accessible.)");
                continue;
            }

            if (!string.Equals(node.NodeType, "File", StringComparison.OrdinalIgnoreCase))
            {
                AppendDocumentHeader(builder, fileId, node.Name);
                builder.Append("\n(Not a file.)");
                continue;
            }

            if (!AiFileText.IsTextFile(node.Name, node.MimeType, ReadOnlySpan<byte>.Empty))
            {
                AppendDocumentHeader(builder, fileId, node.Name);
                builder.Append("\n(Only plain-text files can be read.)");
                continue;
            }

            if (node.Size > AiFileToolDefaults.ReadMaxWholeBytes)
            {
                AppendDocumentHeader(builder, fileId, node.Name);
                builder.Append("\n(This file is larger than 2 MB; read it with files.read and an offset.)");
                continue;
            }

            await using var stream = await InvokeCoreAsync(
                () => ModuleApi.DownloadFileAsync(fileId.ToString("D"), cancellationToken),
                cancellationToken);
            if (stream is null || !stream.CanSeek)
            {
                AppendDocumentHeader(builder, fileId, node.Name);
                builder.Append("\n(File access is unavailable.)");
                continue;
            }

            var probe = new byte[1024];
            var probeRead = await stream.ReadAsync(probe.AsMemory(0, probe.Length), cancellationToken);
            stream.Position = 0;
            if (!AiFileText.IsTextFile(node.Name, node.MimeType, probe.AsSpan(0, probeRead)))
            {
                AppendDocumentHeader(builder, fileId, node.Name);
                builder.Append("\n(Only plain-text files can be read.)");
                continue;
            }

            var limit = Math.Min(perFileLimit, remaining);
            if (limit <= 0)
            {
                break;
            }

            var range = await AiFileText.ReadRangeAsync(stream, 0, limit, cancellationToken);
            AppendDocumentHeader(builder, fileId, node.Name);
            builder.Append(AiFileText.WrapUntrustedDocument(node.Id, node.Name, range.Text));
            if (range.HasMore)
            {
                builder.Append("\n(Excerpt truncated; use files.read with an offset for more.)");
            }

            remaining -= range.Text.Length;
            readCount++;

            await AuditAsync(
                context,
                fileId,
                "FileNode",
                $"ai-tool:files.read_many:conversation={context.ConversationId:D}:file={fileId:D}:bytes={Encoding.UTF8.GetByteCount(range.Text)}",
                cancellationToken);
        }

        if (readCount == 0 && builder.Length == 0)
        {
            return ErrorResult(AiFileReadDefaults.BudgetExceededMessage);
        }

        return new AiToolResult
        {
            Content = builder.ToString(),
            IsError = false
        };
    }

    private static void AppendDocumentHeader(StringBuilder builder, Guid fileId, string name)
    {
        if (builder.Length > 0)
        {
            builder.Append("\n\n");
        }

        builder.Append("# file ").Append(fileId.ToString("D")).Append(" — ").AppendLine(name);
    }
}
