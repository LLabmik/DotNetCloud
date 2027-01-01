using System.Text.Json;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Api;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Modules.AI.Data.Services.Tools;

/// <summary>
/// The <c>files.search</c> read-only tool: finds up to ten metadata matches by file name.
/// </summary>
internal sealed class FilesSearchTool : AiFileToolBase
{
    public FilesSearchTool(
        IDncModuleApi moduleApi,
        IAuditLogger auditLogger,
        ILogger<AiFileToolBase> logger)
        : base(moduleApi, auditLogger, logger)
    {
    }

    /// <inheritdoc />
    public override LlmToolDefinition Definition { get; } = new()
    {
        Name = "files.search",
        Description = "Searches the user's visible files by name and returns up to 10 metadata matches (no file content).",
        ParametersJson = """
            {
              "type": "object",
              "properties": {
                "query": {
                  "type": "string",
                  "description": "Case-insensitive substring to match against file and folder names."
                },
                "type": {
                  "type": "string",
                  "description": "Optional filter: file, folder, a file extension (for example .md), or a MIME prefix (for example text/)."
                }
              },
              "required": ["query"]
            }
            """
    };

    /// <inheritdoc />
    protected override string FailureMessage => AiFileToolDefaults.FileAccessUnavailableMessage;

    /// <inheritdoc />
    protected override async Task<AiToolResult> ExecuteCoreAsync(
        AiToolExecutionContext context,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        var query = GetStringOption(arguments, "query", out var invalidQuery)?.Trim();
        if (invalidQuery || string.IsNullOrWhiteSpace(query))
        {
            return ErrorResult("query is required.");
        }

        if (query.Length > 256)
        {
            query = query[..256];
        }

        var type = GetStringOption(arguments, "type", out var invalidType)?.Trim();
        if (invalidType)
        {
            return ErrorResult("type must be a string.");
        }

        var results = new List<DncFileNode>();
        var queue = new Queue<string?>();
        queue.Enqueue(null);
        var scanned = 0;
        var visitedFolders = 0;

        while (queue.Count > 0
            && visitedFolders < AiFileToolDefaults.SearchMaxFolders
            && scanned < AiFileToolDefaults.SearchMaxNodes
            && results.Count < AiFileToolDefaults.SearchTopResults)
        {
            var parentId = queue.Dequeue();
            visitedFolders++;

            for (var page = 1; page <= 4; page++)
            {
                var batch = await InvokeCoreAsync(
                    () => ModuleApi.ListFilesAsync(
                        parentId,
                        page,
                        500,
                        FileListScopes.Visible,
                        cancellationToken),
                    cancellationToken);

                if (batch is not { Count: > 0 })
                {
                    break;
                }

                scanned += batch.Count;
                foreach (var node in batch)
                {
                    var isFolder = string.Equals(node.NodeType, "Folder", StringComparison.OrdinalIgnoreCase);
                    if (isFolder
                        && visitedFolders + queue.Count < AiFileToolDefaults.SearchMaxFolders)
                    {
                        queue.Enqueue(node.Id);
                    }

                    if (Matches(node, query, type))
                    {
                        results.Add(node);
                        if (results.Count >= AiFileToolDefaults.SearchTopResults)
                        {
                            break;
                        }
                    }
                }

                if (results.Count >= AiFileToolDefaults.SearchTopResults
                    || scanned >= AiFileToolDefaults.SearchMaxNodes
                    || batch.Count < 500)
                {
                    break;
                }
            }
        }

        await AuditAsync(
            context,
            context.ConversationId,
            "Conversation",
            $"ai-tool:files.search:conversation={context.ConversationId:D}:scanned={scanned}:matches={results.Count}",
            cancellationToken);

        return UntrustedJsonResult("files.search", new
        {
            items = results.Select(ToSummary).ToList(),
            scanned
        });
    }

    private static bool Matches(DncFileNode node, string query, string? type)
    {
        if (!node.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(type))
        {
            return true;
        }

        var normalizedType = type.Trim().ToLowerInvariant();
        if (normalizedType is "file" or "folder" or "symboliclink")
        {
            return string.Equals(node.NodeType, normalizedType, StringComparison.OrdinalIgnoreCase);
        }

        var extension = Path.GetExtension(node.Name).ToLowerInvariant();
        var expectedExtension = normalizedType.StartsWith('.') ? normalizedType : "." + normalizedType;
        return string.Equals(extension, expectedExtension, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(node.MimeType)
                && node.MimeType.StartsWith(normalizedType, StringComparison.OrdinalIgnoreCase));
    }
}
