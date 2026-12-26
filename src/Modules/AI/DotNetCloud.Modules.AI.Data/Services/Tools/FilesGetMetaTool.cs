using System.Text.Json;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Api;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Modules.AI.Data.Services.Tools;

/// <summary>
/// The <c>files.get_meta</c> read-only tool: resolves metadata for one visible file or folder.
/// </summary>
internal sealed class FilesGetMetaTool : AiFileToolBase
{
    public FilesGetMetaTool(
        IDncModuleApi moduleApi,
        IAuditLogger auditLogger,
        ILogger<AiFileToolBase> logger)
        : base(moduleApi, auditLogger, logger)
    {
    }

    /// <inheritdoc />
    public override LlmToolDefinition Definition { get; } = new()
    {
        Name = "files.get_meta",
        Description = "Gets metadata (name, type, MIME type, size, parent) for one file or folder the user can access.",
        ParametersJson = """
            {
              "type": "object",
              "properties": {
                "fileId": {
                  "type": "string",
                  "description": "The file or folder node id."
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
        var rawFileId = GetStringOption(arguments, "fileId", out var invalidFileId);
        if (invalidFileId
            || string.IsNullOrWhiteSpace(rawFileId)
            || !Guid.TryParse(rawFileId, out var fileId)
            || fileId == Guid.Empty)
        {
            return ErrorResult(FailureMessage);
        }

        var node = await InvokeCoreAsync(
            () => ModuleApi.GetNodeInfoAsync(fileId.ToString("D"), cancellationToken),
            cancellationToken);

        if (node is null)
        {
            return ErrorResult(FailureMessage);
        }

        await AuditAsync(
            context,
            fileId,
            "FileNode",
            $"ai-tool:files.get_meta:conversation={context.ConversationId:D}:file={fileId:D}:bytes=0",
            cancellationToken);

        return UntrustedJsonResult("files.get_meta", ToSummary(node));
    }
}
