using System.Text.Json;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Api;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Modules.AI.Data.Services.Tools;

/// <summary>
/// The <c>files.list</c> read-only tool: lists one folder of the user's visible files.
/// </summary>
internal sealed class FilesListTool : AiFileToolBase
{
    public FilesListTool(
        IDncModuleApi moduleApi,
        IAuditLogger auditLogger,
        ILogger<AiFileToolBase> logger)
        : base(moduleApi, auditLogger, logger)
    {
    }

    /// <inheritdoc />
    public override LlmToolDefinition Definition { get; } = new()
    {
        Name = "files.list",
        Description = "Lists one folder of the user's files, 25 items per page. Use scope 'visible' to include files shared with the user.",
        ParametersJson = """
            {
              "type": "object",
              "properties": {
                "scope": {
                  "type": "string",
                  "enum": ["own", "shared", "visible"],
                  "description": "Which files to list: own (default), shared, or visible (own plus shared)."
                },
                "folderId": {
                  "type": "string",
                  "description": "Folder node id. Omit for the root of the selected scope."
                },
                "page": {
                  "type": "integer",
                  "minimum": 1,
                  "description": "One-based page number."
                }
              }
            }
            """
    };

    /// <inheritdoc />
    protected override async Task<AiToolResult> ExecuteCoreAsync(
        AiToolExecutionContext context,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        var rawScope = GetStringOption(arguments, "scope", out var invalidScope);
        if (invalidScope)
        {
            return ErrorResult("scope must be 'own', 'shared' or 'visible'.");
        }

        var scope = string.IsNullOrWhiteSpace(rawScope) ? FileListScopes.Own : rawScope;
        if (!FileListScopes.TryNormalize(scope, out var normalizedScope))
        {
            return ErrorResult("scope must be 'own', 'shared' or 'visible'.");
        }

        var rawFolderId = GetStringOption(arguments, "folderId", out var invalidFolder);
        if (invalidFolder)
        {
            return ErrorResult("folderId must be a valid folder id.");
        }

        string? folderId = null;
        if (!string.IsNullOrWhiteSpace(rawFolderId))
        {
            if (!Guid.TryParse(rawFolderId, out var parsedFolder) || parsedFolder == Guid.Empty)
            {
                return ErrorResult("folderId must be a valid folder id.");
            }

            folderId = parsedFolder.ToString("D");
        }

        if (!TryGetIntOption(arguments, "page", out var rawPage, out var invalidPage))
        {
            return ErrorResult("page must be an integer.");
        }

        if (invalidPage)
        {
            return ErrorResult("page must be an integer.");
        }

        var page = Math.Max(1, rawPage ?? 1);
        var nodes = await InvokeCoreAsync(
            () => ModuleApi.ListFilesAsync(
                folderId,
                page,
                AiFileToolDefaults.ListPageSize,
                normalizedScope,
                cancellationToken),
            cancellationToken);

        var items = (nodes ?? []).Take(AiFileToolDefaults.ListPageSize).Select(ToSummary).ToList();
        await AuditAsync(
            context,
            context.ConversationId,
            "Conversation",
            $"ai-tool:files.list:conversation={context.ConversationId:D}:scope={normalizedScope}:page={page}:count={items.Count}",
            cancellationToken);

        return UntrustedJsonResult("files.list", new
        {
            items,
            page,
            pageSize = AiFileToolDefaults.ListPageSize,
            scope = normalizedScope
        });
    }
}
