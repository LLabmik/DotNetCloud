using DotNetCloud.Core.Modules;

namespace DotNetCloud.Modules.AI.Data.Services.Tools;

/// <summary>
/// Constants and bounded limits for the AI module's file write tools.
/// </summary>
internal static class AiFileWriteDefaults
{
    public const string ModuleId = "dotnetcloud.ai";
    public const string FilesWriteScope = ModuleScopes.FilesWrite;

    /// <summary>Largest UTF-8 payload accepted for a single write (create or append text).</summary>
    public const int MaxWriteBytes = 256 * 1024;

    /// <summary>Largest append or replacement text accepted in one call.</summary>
    public const int MaxAppendChars = 32_000;

    /// <summary>Largest existing file the append/update tools may rewrite (matches the read cap).</summary>
    public const long MaxRewriteBytes = 2L * 1024 * 1024;

    /// <summary>Writes allowed per user message.</summary>
    public const int WritesPerMessage = 3;

    /// <summary>Maximum characters of the proposed text preview included in the confirmation prompt.</summary>
    public const int PreviewChars = 200;

    public const string ConsentRequiredMessage =
        "The assistant needs permission to change your files (`files:write`). A permission bar appears "
        + "at the top of the AI Assistant page — ask the user to press Approve on it, then try again.";

    public const string CapabilityNotGrantedMessage =
        "The AI Assistant does not have file write access enabled. An administrator must grant the `IFileWriter` capability to `dotnetcloud.ai`.";

    public const string FileAccessUnavailableMessage = "File access is unavailable.";
    public const string FileNotAccessibleMessage = "File not found or not accessible.";

    public const string BinaryFileMessage =
        "Only plain-text files can be written. This file is binary or an unsupported archive/media type.";

    public const string FileReadOnlyMessage =
        "This file is read-only (default content); copy it first.";

    public const string FileTooLargeMessage =
        "This file is larger than 2 MB and cannot be rewritten by the assistant.";

    public const string PayloadTooLargeMessage =
        "The proposed content is larger than the 256 KB write limit.";

    public const string TextTooLongMessage =
        "The text is longer than the 32000-character limit for one write.";

    public static readonly string BudgetExceededMessage =
        $"At most {WritesPerMessage} file writes are allowed per user message.";

    public const string ConfirmationRequiredMessage =
        "This file write requires explicit user confirmation. Do not assume it has run; " +
        "ask the user to press Confirm or Decline in the chat UI.";

    public const string ConfirmationExpiredOrDecidedMessage =
        "This confirmation has already been decided.";
}
