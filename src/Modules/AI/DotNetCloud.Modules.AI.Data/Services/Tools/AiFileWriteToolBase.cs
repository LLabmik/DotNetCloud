using System.Text.Json;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Api;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Modules.AI.Data.Services.Tools;

/// <summary>
/// Shared budget, proposal creation and consent mapping for the AI file write tools. Every write
/// is proposed first and only executes when the user confirms it in the chat UI.
/// </summary>
internal abstract class AiFileWriteToolBase : AiFileToolBase
{
    private readonly AiFileWriteService _writeService;
    private readonly IAiFileWriteConfirmationService _confirmations;

    protected AiFileWriteToolBase(
        IDncModuleApi moduleApi,
        IAuditLogger auditLogger,
        AiFileWriteService writeService,
        IAiFileWriteConfirmationService confirmations,
        ILogger<AiFileToolBase> logger)
        : base(moduleApi, auditLogger, logger)
    {
        ArgumentNullException.ThrowIfNull(writeService);
        ArgumentNullException.ThrowIfNull(confirmations);

        _writeService = writeService;
        _confirmations = confirmations;
    }

    /// <inheritdoc />
    protected override string RequiredScope => AiFileWriteDefaults.FilesWriteScope;

    /// <inheritdoc />
    protected override string FailureMessage => AiFileWriteDefaults.FileNotAccessibleMessage;

    /// <summary>The write service used to resolve and audit the proposal.</summary>
    protected AiFileWriteService WriteService => _writeService;

    /// <summary>Consumes one write-budget slot for the current user message.</summary>
    /// <returns>An error result when the per-message budget is exhausted; otherwise <see langword="null"/>.</returns>
    protected static AiToolResult? TryConsumeBudget(AiToolExecutionContext context)
    {
        var budget = context.FileWriteBudget ?? new AiFileWriteBudget(AiFileWriteDefaults.WritesPerMessage);
        return budget.TryConsume() ? null : ErrorResult(AiFileWriteDefaults.BudgetExceededMessage);
    }

    /// <summary>Stores the resolved write and returns the model-facing confirmation result.</summary>
    protected async Task<AiToolResult> ProposeAsync(
        AiToolExecutionContext context,
        AiFileWriteProposal proposal,
        CancellationToken cancellationToken)
    {
        var toolCallId = string.IsNullOrWhiteSpace(context.ToolCallId)
            ? Guid.CreateVersion7().ToString("N")
            : context.ToolCallId;

        var stored = await _confirmations.ProposeAsync(
            context.ConversationId,
            context.Caller.UserId,
            toolCallId,
            proposal,
            cancellationToken);

        return new AiToolResult
        {
            Content = AiFileWriteDefaults.ConfirmationRequiredMessage,
            FileWriteConfirmationRequired = true,
            FileWriteConfirmationId = stored.ToolCallId,
            FileWriteAction = stored.Action,
            FileWriteFileName = stored.FileName,
            FileWriteSummary = stored.Summary
        };
    }
}

/// <summary>The <c>files.create</c> tool: proposes creating a new text file after confirmation.</summary>
internal sealed class FilesCreateTool : AiFileWriteToolBase
{
    public FilesCreateTool(
        IDncModuleApi moduleApi,
        IAuditLogger auditLogger,
        AiFileWriteService writeService,
        IAiFileWriteConfirmationService confirmations,
        ILogger<AiFileToolBase> logger)
        : base(moduleApi, auditLogger, writeService, confirmations, logger)
    {
    }

    /// <inheritdoc />
    public override LlmToolDefinition Definition { get; } = new()
    {
        Name = "files.create",
        Description = "Propose creating a new plain-text file in the user's own files. Nothing is written until the user confirms.",
        ParametersJson = """
            {
              "type": "object",
              "properties": {
                "name": { "type": "string", "description": "New file name, for example notes.md." },
                "content": { "type": "string", "description": "Complete UTF-8 text content (up to 256 KB)." },
                "parentId": { "type": "string", "description": "Target folder id. Omit for the user's root." },
                "contentType": { "type": "string", "description": "Optional MIME type; inferred from the extension." }
              },
              "required": ["name", "content"]
            }
            """
    };

    /// <inheritdoc />
    protected override async Task<AiToolResult> ExecuteCoreAsync(
        AiToolExecutionContext context,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        if (TryConsumeBudget(context) is { } budgetError)
        {
            return budgetError;
        }

        var name = GetStringOption(arguments, "name", out var invalidName);
        if (invalidName)
        {
            return ErrorResult("name must be a string.");
        }

        var content = GetStringOption(arguments, "content", out var invalidContent);
        if (invalidContent)
        {
            return ErrorResult("content must be a string.");
        }

        var contentType = GetStringOption(arguments, "contentType", out var invalidType);
        if (invalidType)
        {
            return ErrorResult("contentType must be a string.");
        }

        var rawParentId = GetStringOption(arguments, "parentId", out var invalidParent);
        if (invalidParent)
        {
            return ErrorResult("parentId must be a valid folder id.");
        }

        Guid? parentId = null;
        if (!string.IsNullOrWhiteSpace(rawParentId))
        {
            if (!Guid.TryParse(rawParentId, out var parsed) || parsed == Guid.Empty)
            {
                return ErrorResult("parentId must be a valid folder id.");
            }

            parentId = parsed;
        }

        var proposal = await InvokeCoreAsync(
            () => WriteService.PrepareCreateAsync(parentId, name, contentType, content, cancellationToken),
            cancellationToken);

        return await ProposeAsync(context, proposal, cancellationToken);
    }
}

/// <summary>The <c>files.append</c> tool: proposes appending text to an existing text file.</summary>
internal sealed class FilesAppendTool : AiFileWriteToolBase
{
    public FilesAppendTool(
        IDncModuleApi moduleApi,
        IAuditLogger auditLogger,
        AiFileWriteService writeService,
        IAiFileWriteConfirmationService confirmations,
        ILogger<AiFileToolBase> logger)
        : base(moduleApi, auditLogger, writeService, confirmations, logger)
    {
    }

    /// <inheritdoc />
    public override LlmToolDefinition Definition { get; } = new()
    {
        Name = "files.append",
        Description = "Propose appending text to the end of one plain-text file in the user's own files. Nothing is written until the user confirms.",
        ParametersJson = """
            {
              "type": "object",
              "properties": {
                "fileId": { "type": "string", "description": "The file node id." },
                "text": { "type": "string", "description": "Text to append (up to 32000 characters)." }
              },
              "required": ["fileId", "text"]
            }
            """
    };

    /// <inheritdoc />
    protected override async Task<AiToolResult> ExecuteCoreAsync(
        AiToolExecutionContext context,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        if (TryConsumeBudget(context) is { } budgetError)
        {
            return budgetError;
        }

        var rawFileId = GetStringOption(arguments, "fileId", out var invalidFileId);
        if (invalidFileId
            || string.IsNullOrWhiteSpace(rawFileId)
            || !Guid.TryParse(rawFileId, out var fileId)
            || fileId == Guid.Empty)
        {
            return ErrorResult(FailureMessage);
        }

        var text = GetStringOption(arguments, "text", out var invalidText);
        if (invalidText)
        {
            return ErrorResult("text must be a string.");
        }

        var proposal = await InvokeCoreAsync(
            () => WriteService.PrepareAppendAsync(fileId, text, cancellationToken),
            cancellationToken);

        return await ProposeAsync(context, proposal, cancellationToken);
    }
}

/// <summary>The <c>files.update</c> tool: proposes a find/replace edit in an existing text file.</summary>
internal sealed class FilesUpdateTool : AiFileWriteToolBase
{
    public FilesUpdateTool(
        IDncModuleApi moduleApi,
        IAuditLogger auditLogger,
        AiFileWriteService writeService,
        IAiFileWriteConfirmationService confirmations,
        ILogger<AiFileToolBase> logger)
        : base(moduleApi, auditLogger, writeService, confirmations, logger)
    {
    }

    /// <inheritdoc />
    public override LlmToolDefinition Definition { get; } = new()
    {
        Name = "files.update",
        Description = "Propose replacing text in one plain-text file in the user's own files. The text must match exactly once unless replaceAll is true. Nothing is written until the user confirms.",
        ParametersJson = """
            {
              "type": "object",
              "properties": {
                "fileId": { "type": "string", "description": "The file node id." },
                "find": { "type": "string", "description": "Exact text to replace." },
                "replace": { "type": "string", "description": "Replacement text (may be empty)." },
                "replaceAll": { "type": "boolean", "description": "Replace every occurrence instead of requiring one match." }
              },
              "required": ["fileId", "find", "replace"]
            }
            """
    };

    /// <inheritdoc />
    protected override async Task<AiToolResult> ExecuteCoreAsync(
        AiToolExecutionContext context,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        if (TryConsumeBudget(context) is { } budgetError)
        {
            return budgetError;
        }

        var rawFileId = GetStringOption(arguments, "fileId", out var invalidFileId);
        if (invalidFileId
            || string.IsNullOrWhiteSpace(rawFileId)
            || !Guid.TryParse(rawFileId, out var fileId)
            || fileId == Guid.Empty)
        {
            return ErrorResult(FailureMessage);
        }

        var find = GetStringOption(arguments, "find", out var invalidFind);
        if (invalidFind)
        {
            return ErrorResult("find must be a string.");
        }

        var replace = GetStringOption(arguments, "replace", out var invalidReplace);
        if (invalidReplace)
        {
            return ErrorResult("replace must be a string.");
        }

        var replaceAll = false;
        if (TryGetProperty(arguments, "replaceAll", out var replaceAllElement)
            && replaceAllElement.ValueKind != JsonValueKind.Null)
        {
            if (replaceAllElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                return ErrorResult("replaceAll must be a boolean.");
            }

            replaceAll = replaceAllElement.GetBoolean();
        }

        var proposal = await InvokeCoreAsync(
            () => WriteService.PrepareUpdateAsync(fileId, find, replace, replaceAll, cancellationToken),
            cancellationToken);

        return await ProposeAsync(context, proposal, cancellationToken);
    }
}
