using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.DTOs.Search;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Search.Extraction;

/// <summary>
/// Orchestrates content extraction from binary documents using registered <see cref="IContentExtractor"/> implementations.
/// Selects the appropriate extractor based on MIME type and enforces content size limits.
/// </summary>
public sealed class ContentExtractionService
{
    private readonly IEnumerable<IContentExtractor> _extractors;
    private readonly ILogger<ContentExtractionService> _logger;

    /// <summary>Maximum text length to index from extracted content (100KB).</summary>
    public const int MaxContentLength = 102400;

    /// <summary>Initializes a new instance of the <see cref="ContentExtractionService"/> class.</summary>
    public ContentExtractionService(IEnumerable<IContentExtractor> extractors, ILogger<ContentExtractionService> logger)
    {
        _extractors = extractors;
        _logger = logger;
    }

    /// <summary>
    /// Extracts text content from a document stream using the appropriate extractor.
    /// </summary>
    /// <param name="fileStream">The document content stream.</param>
    /// <param name="mimeType">The MIME type of the document.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The extracted content, or null if no extractor supports the MIME type or extraction fails.</returns>
    public async Task<ExtractedContent?> ExtractAsync(Stream fileStream, string mimeType, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fileStream);

        if (string.IsNullOrWhiteSpace(mimeType))
        {
            _logger.LogDebug("No MIME type provided, skipping extraction");
            return null;
        }

        var extractor = _extractors.FirstOrDefault(e => e.CanExtract(mimeType));
        if (extractor is null)
        {
            _logger.LogDebug("No extractor found for MIME type {MimeType}", mimeType);
            return null;
        }

        try
        {
            var result = await extractor.ExtractAsync(fileStream, mimeType, cancellationToken);
            if (result is null)
                return null;

            // Truncate to max length
            var text = result.Text.Length > MaxContentLength
                ? result.Text[..MaxContentLength]
                : result.Text;

            return new ExtractedContent
            {
                Text = text,
                Metadata = result.Metadata
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Content extraction failed for MIME type {MimeType}", mimeType);
            return null;
        }
    }

    /// <summary>
    /// Extracts text content from a byte array using the appropriate extractor.
    /// Entry point used by the out-of-process extraction worker's gRPC service.
    /// </summary>
    /// <param name="content">The document content as a byte array.</param>
    /// <param name="mimeType">The MIME type of the document.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The extracted content, or null if no extractor supports the MIME type or extraction fails.</returns>
    public async Task<ExtractedContent?> ExtractAsync(byte[] content, string mimeType, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);

        using var ms = new MemoryStream(content, writable: false);
        return await ExtractAsync(ms, mimeType, cancellationToken);
    }

    /// <summary>
    /// Checks whether any registered extractor supports the given MIME type.
    /// </summary>
    public bool CanExtract(string mimeType)
    {
        return _extractors.Any(e => e.CanExtract(mimeType));
    }

    /// <summary>
    /// Extracts a bounded range from a spreadsheet (sheet names and optionally rows of one sheet).
    /// Returns null when the MIME type is not a supported spreadsheet or extraction fails.
    /// </summary>
    /// <param name="content">The spreadsheet bytes.</param>
    /// <param name="mimeType">The spreadsheet MIME type.</param>
    /// <param name="sheetName">Sheet to read; <see langword="null"/> reads the first sheet.</param>
    /// <param name="fromRow">1-based first row to return.</param>
    /// <param name="maxRows">Maximum rows to return; 0 lists sheet names only.</param>
    /// <param name="maxColumns">Maximum columns per row.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The extracted slice, or <see langword="null"/>.</returns>
    public Task<ExtractedSheet?> ExtractSheetAsync(
        byte[] content,
        string mimeType,
        string? sheetName = null,
        int fromRow = 1,
        int maxRows = 50,
        int maxColumns = 30,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);

        if (!SpreadsheetRangeExtractor.CanExtract(mimeType))
        {
            return Task.FromResult<ExtractedSheet?>(null);
        }

        try
        {
            using var stream = new MemoryStream(content, writable: false);
            return Task.FromResult(
                SpreadsheetRangeExtractor.Extract(stream, mimeType, sheetName, fromRow, maxRows, maxColumns, cancellationToken));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Spreadsheet extraction failed for MIME type {MimeType}", mimeType);
            return Task.FromResult<ExtractedSheet?>(null);
        }
    }
}
