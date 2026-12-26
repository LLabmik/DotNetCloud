using System.Text;
using System.Text.Json;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Api;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Modules.AI.Data.Services.Tools;

/// <summary>
/// The <c>files.read</c> read-only tool: returns a bounded, untrusted-wrapped text excerpt.
/// </summary>
internal sealed class FilesReadTool : AiFileToolBase
{
    private readonly IAiSettingsProvider _settingsProvider;

    public FilesReadTool(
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
        Name = "files.read",
        Description = "Reads a bounded text excerpt from one visible file. Returns text wrapped in an untrusted document. Default length is 8000 characters, maximum 32000.",
        ParametersJson = """
            {
              "type": "object",
              "properties": {
                "fileId": {
                  "type": "string",
                  "description": "The file node id."
                },
                "offset": {
                  "type": "integer",
                  "minimum": 0,
                  "description": "Zero-based character offset to start reading from."
                },
                "length": {
                  "type": "integer",
                  "minimum": 1,
                  "maximum": 32000,
                  "description": "Number of characters to read (default 8000, maximum 32000)."
                }
              },
              "required": ["fileId"]
            }
            """
    };

    /// <inheritdoc />
    protected override string FailureMessage => AiFileToolDefaults.FileNotAccessibleMessage;

    /// <inheritdoc />
    protected override async Task<AiToolResult> ExecuteCoreAsync(
        AiToolExecutionContext context,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        var readBudget = context.FileReadBudget ?? new AiFileReadBudget(AiFileReadDefaults.ReadsPerMessage);
        if (!readBudget.TryConsume())
        {
            return ErrorResult(AiFileReadDefaults.BudgetExceededMessage);
        }

        var rawFileId = GetStringOption(arguments, "fileId", out var invalidFileId);
        if (invalidFileId
            || string.IsNullOrWhiteSpace(rawFileId)
            || !Guid.TryParse(rawFileId, out var fileId)
            || fileId == Guid.Empty)
        {
            return ErrorResult(FailureMessage);
        }

        if (!TryGetIntOption(arguments, "offset", out var rawOffset, out var invalidOffset))
        {
            return ErrorResult("offset must be an integer.");
        }

        if (invalidOffset)
        {
            return ErrorResult("offset must be an integer.");
        }

        if (!TryGetIntOption(arguments, "length", out var rawLength, out var invalidLength))
        {
            return ErrorResult("length must be an integer.");
        }

        if (invalidLength)
        {
            return ErrorResult("length must be an integer.");
        }

        var offset = rawOffset ?? 0;
        if (offset < 0)
        {
            return ErrorResult("offset must be 0 or greater.");
        }

        if (rawLength is <= 0)
        {
            return ErrorResult($"length must be between 1 and {AiFileToolDefaults.ReadMaxChars}.");
        }

        if (rawLength > AiFileToolDefaults.ReadMaxChars)
        {
            rawLength = AiFileToolDefaults.ReadMaxChars;
        }

        var defaultLength = await _settingsProvider.GetFileExcerptMaxCharsAsync(cancellationToken);
        if (defaultLength <= 0)
        {
            defaultLength = AiContextDefaults.FileExcerptMaxChars;
        }

        var length = Math.Min(rawLength ?? defaultLength, AiFileToolDefaults.ReadMaxChars);
        if (length <= 0)
        {
            length = 1;
        }

        var isRanged = rawOffset.HasValue || rawLength.HasValue;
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

        if (node.Size > AiFileToolDefaults.ReadMaxWholeBytes && !isRanged)
        {
            return ErrorResult(AiFileToolDefaults.FileTooLargeMessage);
        }

        // Reject files whose name/MIME already identifies binary content before downloading bytes.
        if (!AiFileText.IsTextFile(node.Name, node.MimeType, ReadOnlySpan<byte>.Empty))
        {
            return ErrorResult(AiFileToolDefaults.BinaryFileMessage);
        }

        await using var stream = await InvokeCoreAsync(
            () => ModuleApi.DownloadFileAsync(fileId.ToString("D"), cancellationToken),
            cancellationToken);

        if (stream is null)
        {
            return ErrorResult(FailureMessage);
        }

        if (!stream.CanSeek)
        {
            return ErrorResult(FailureMessage);
        }

        if (node.Size <= 0
            && stream.Length > AiFileToolDefaults.ReadMaxWholeBytes
            && !isRanged)
        {
            return ErrorResult(AiFileToolDefaults.FileTooLargeMessage);
        }

        var header = new byte[1024];
        var headerRead = await stream.ReadAsync(header.AsMemory(0, header.Length), cancellationToken);
        stream.Position = 0;

        if (!AiFileText.IsTextFile(node.Name, node.MimeType, header.AsSpan(0, headerRead)))
        {
            return ErrorResult(AiFileToolDefaults.BinaryFileMessage);
        }

        var range = await AiFileText.ReadRangeAsync(stream, offset, length, cancellationToken);
        var envelopeHeader = AiFileText.BuildUntrustedDocumentHeader(node.Id, node.Name);
        var content = AiFileText.WrapUntrustedDocument(node.Id, node.Name, range.Text);
        var bytes = Encoding.UTF8.GetByteCount(range.Text);

        await AuditAsync(
            context,
            fileId,
            "FileNode",
            $"ai-tool:files.read:conversation={context.ConversationId:D}:file={fileId:D}:bytes={bytes}",
            cancellationToken);

        return new AiToolResult
        {
            Content = content,
            IsError = false,
            StartOffset = offset,
            // Continue after the raw characters consumed (control-character stripping can make
            // the visible text shorter, which would otherwise repeat the same offset forever).
            ContinueOffset = range.HasMore ? offset + range.RawLength : null,
            ContinueParameter = "offset",
            WrapperPrefixChars = envelopeHeader.Length,
            WrapperSuffix = AiFileText.UntrustedDocumentFooter
        };
    }
}
