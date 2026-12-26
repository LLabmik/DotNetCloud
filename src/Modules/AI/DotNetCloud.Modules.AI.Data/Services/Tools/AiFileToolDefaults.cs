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
        "The assistant needs permission to read your files (`files:read`). A permission bar appears at "
        + "the top of the AI Assistant page — ask the user to press Approve on it, then try again.";

    public const string CapabilityNotGrantedMessage =
        "The AI Assistant does not have file access enabled. An administrator must grant the `IFileDirectory` capability to `dotnetcloud.ai`.";

    public const string FileNotAccessibleMessage = "File not found or not accessible.";
    public const string FileAccessUnavailableMessage = "File access is unavailable.";

    public const string BinaryFileMessage =
        "Only plain-text files can be read. This file is binary or an unsupported archive/media type.";

    public const string FileTooLargeMessage =
        "This file is larger than 2 MB. Provide an offset and length to read a portion.";
}

/// <summary>
/// Constants and bounded limits for the richer file content tools (documents, spreadsheets,
/// content search and cross-file reads).
/// </summary>
internal static class AiFileReadDefaults
{
    /// <summary>Content reads allowed per user message.</summary>
    public const int ReadsPerMessage = 6;

    /// <summary>Default characters returned by a document extraction.</summary>
    public const int DocumentDefaultChars = 8_000;

    /// <summary>Maximum characters returned by a document extraction.</summary>
    public const int DocumentMaxChars = 32_000;

    /// <summary>Default rows returned by a sheet range read.</summary>
    public const int SheetDefaultRows = 50;

    /// <summary>Maximum rows returned by a sheet range read.</summary>
    public const int SheetMaxRows = 200;

    /// <summary>Maximum columns returned per sheet row.</summary>
    public const int SheetMaxColumns = 30;

    /// <summary>Maximum files accepted by one <c>files.read_many</c> call.</summary>
    public const int ReadManyMaxFiles = 6;

    /// <summary>Maximum total excerpt characters returned by one <c>files.read_many</c> call.</summary>
    public const int ReadManyTotalChars = 24_000;

    /// <summary>Maximum excerpt characters returned per file by <c>files.read_many</c>.</summary>
    public const int ReadManyPerFileChars = 8_000;

    /// <summary>Page size used by <c>files.search_content</c>.</summary>
    public const int SearchPageSize = 10;

    public static readonly string BudgetExceededMessage =
        $"At most {ReadsPerMessage} file content reads are allowed per user message.";

    public const string ExtractionUnavailableMessage =
        "Document extraction is unavailable right now.";
}
