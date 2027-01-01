using DotNetCloud.Core.DTOs.Search;

namespace DotNetCloud.Core.Search;

/// <summary>
/// Abstraction over the out-of-process content extraction worker.
/// </summary>
public interface IExtractionService
{
    /// <summary>
    /// Extracts plain text from binary document content.
    /// Returns null if no extractor supports the MIME type or extraction fails.
    /// </summary>
    Task<ExtractedContent?> ExtractAsync(byte[] content, string mimeType, CancellationToken cancellationToken = default);

    /// <summary>
    /// Extracts a bounded slice of a spreadsheet (sheet names and optionally rows of one sheet).
    /// Returns null if the MIME type is not a supported spreadsheet or extraction fails.
    /// </summary>
    /// <param name="content">The file bytes.</param>
    /// <param name="mimeType">The spreadsheet MIME type.</param>
    /// <param name="sheetName">Sheet to read; <see langword="null"/> reads the first sheet.</param>
    /// <param name="fromRow">1-based first row to return.</param>
    /// <param name="maxRows">Maximum rows to return; 0 requests sheet names only (cap 200).</param>
    /// <param name="maxColumns">Maximum columns per row (cap 30).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The extracted slice, or <see langword="null"/>.</returns>
    Task<ExtractedSheet?> ExtractSheetAsync(
        byte[] content,
        string mimeType,
        string? sheetName = null,
        int fromRow = 1,
        int maxRows = 50,
        int maxColumns = 30,
        CancellationToken cancellationToken = default) => Task.FromResult<ExtractedSheet?>(null);
}
