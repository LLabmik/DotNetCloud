using DotNetCloud.Core.Modules;

namespace DotNetCloud.Modules.AI.Data.Services.Tools;

/// <summary>
/// Constants and bounded limits for the AI module's read-only file tools.
/// </summary>
internal static class AiFileToolDefaults
{
    public const string ModuleId = "dotnetcloud.ai";
    public const string FilesReadScope = ModuleScopes.FilesRead;

    public const int ListPageSize = 25;
    public const int SearchTopResults = 10;
    public const int SearchMaxNodes = 500;
    public const int SearchMaxFolders = 50;
    public const int ReadMaxChars = 32_000;
    public const long ReadMaxWholeBytes = 2L * 1024 * 1024;

    public const string ConsentRequiredMessage =
        "The assistant needs permission to read your files. Ask the user to grant the `files:read` permission for the AI Assistant, then try again.";

    public const string CapabilityNotGrantedMessage =
        "The AI Assistant does not have file access enabled. An administrator must grant the `IFileDirectory` capability to `dotnetcloud.ai`.";

    public const string FileNotAccessibleMessage = "File not found or not accessible.";
    public const string FileAccessUnavailableMessage = "File access is unavailable.";

    public const string BinaryFileMessage =
        "Only plain-text files can be read. This file is binary or an unsupported archive/media type.";

    public const string FileTooLargeMessage =
        "This file is larger than 2 MB. Provide an offset and length to read a portion.";
}
