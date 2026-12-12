using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Processing;

namespace DotNetCloud.Modules.Files.Services;

/// <summary>
/// Generates JPEG thumbnails from raster images, video first frames, and PDF first pages,
/// then caches them on disk.
/// Thumbnails are stored in a two-level directory structure under the storage root to avoid
/// large flat directories (e.g. <c>.thumbnails/ab/abcdef01..._{size}.jpg</c>).
/// </summary>
public sealed class ThumbnailService : IThumbnailService
{
    /// <summary>
    /// Largest image, in decoded pixels, that thumbnail generation will decode. A small file can
    /// declare enormous dimensions; decoding it without a bound allocated gigabytes and killed the
    /// module process.
    /// </summary>
    private const long MaxDecodedPixels = 100_000_000;

    private static readonly HashSet<string> _supportedImageMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/jpeg",
        "image/jpg",
        "image/png",
        "image/gif",
        "image/webp",
        "image/bmp",
        "image/tiff"
    };

    private static readonly HashSet<string> _supportedVideoMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "video/mp4",
        "video/mpeg",
        "video/quicktime",
        "video/x-msvideo",
        "video/x-matroska",
        "video/webm"
    };

    private readonly string _cacheRoot;
    private readonly IVideoFrameExtractor _videoFrameExtractor;
    private readonly IPdfPageRenderer _pdfPageRenderer;
    private readonly ILogger<ThumbnailService> _logger;

    /// <summary>
    /// Initialises the thumbnail service, resolving the cache root from configuration.
    /// </summary>
    public ThumbnailService(
        IConfiguration configuration,
        IVideoFrameExtractor videoFrameExtractor,
        IPdfPageRenderer pdfPageRenderer,
        ILogger<ThumbnailService> logger)
    {
        _videoFrameExtractor = videoFrameExtractor;
        _pdfPageRenderer = pdfPageRenderer;
        _logger = logger;
        var storageRoot = configuration["Files:StoragePath"]
            ?? configuration["Files:Storage:RootPath"]
            ?? Path.GetTempPath();
        _cacheRoot = Path.Combine(storageRoot, ".thumbnails");
        Directory.CreateDirectory(_cacheRoot);
    }

    /// <inheritdoc />
    public Task<(Stream? Data, string? ContentType)> GetThumbnailAsync(
        Guid fileNodeId,
        ThumbnailSize size,
        CancellationToken cancellationToken = default)
    {
        var path = BuildCachePath(fileNodeId, size);
        if (!File.Exists(path))
            return Task.FromResult<(Stream?, string?)>((null, null));

        Stream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
        return Task.FromResult<(Stream?, string?)>((stream, "image/jpeg"));
    }

    /// <inheritdoc />
    public async Task<(Stream? Data, string? ContentType, DateTime? CapturedAtUtc)> GetOrGenerateThumbnailAsync(
        Guid fileNodeId,
        ThumbnailSize size,
        string storagePath,
        string mimeType,
        CancellationToken cancellationToken = default)
    {
        // 1. Check cache first. A cached thumbnail means generation already ran, so there is
        //    nothing left to capture and no EXIF timestamp is returned on this path.
        var (data, contentType) = await GetThumbnailAsync(fileNodeId, size, cancellationToken).ConfigureAwait(false);
        if (data is not null)
            return (data, contentType, null);

        // 2. Cache miss — only raster images support lazy generation (video/PDF need external tools)
        if (!_supportedImageMimeTypes.Contains(mimeType))
        {
            _logger.LogDebug(
                "No cached thumbnail for {FileId} and MIME type {MimeType} does not support lazy generation.",
                fileNodeId, mimeType);
            return (null, null, null);
        }

        // 3. Generate all sizes, then retry
        var capturedAtUtc = await GenerateThumbnailAsync(fileNodeId, storagePath, mimeType, cancellationToken).ConfigureAwait(false);
        var (generatedData, generatedContentType) = await GetThumbnailAsync(fileNodeId, size, cancellationToken).ConfigureAwait(false);
        return (generatedData, generatedContentType, capturedAtUtc);
    }

    /// <inheritdoc />
    public async Task<DateTime?> GenerateThumbnailAsync(
        Guid fileNodeId,
        string storagePath,
        string mimeType,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(storagePath))
        {
            _logger.LogWarning("Cannot generate thumbnail — source file not found: {Path}", storagePath);
            return null;
        }

        if (_supportedImageMimeTypes.Contains(mimeType))
        {
            return await GenerateFromImageAsync(fileNodeId, storagePath, cancellationToken);
        }

        if (_supportedVideoMimeTypes.Contains(mimeType))
        {
            await GenerateFromVideoAsync(fileNodeId, storagePath, cancellationToken);
            return null;
        }

        if (string.Equals(mimeType, "application/pdf", StringComparison.OrdinalIgnoreCase))
        {
            await GenerateFromPdfAsync(fileNodeId, storagePath, cancellationToken);
        }

        return null;
    }

    /// <inheritdoc />
    public async Task<DateTime?> GenerateThumbnailFromStreamAsync(
        Guid fileNodeId,
        Stream contentStream,
        string mimeType,
        CancellationToken cancellationToken = default)
    {
        if (!_supportedImageMimeTypes.Contains(mimeType))
        {
            _logger.LogDebug("Unsupported MIME type for stream thumbnail: {MimeType}", mimeType);
            return null;
        }

        try
        {
            if (!await FitsPixelBudgetAsync(contentStream, cancellationToken))
            {
                _logger.LogWarning(
                    "Refusing to decode a thumbnail stream for file {FileId}: the image exceeds the pixel budget.",
                    fileNodeId);
                return null;
            }

            using var image = await Image.LoadAsync(contentStream, cancellationToken);
            return await GenerateResizedThumbnailsAsync(fileNodeId, image, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to generate thumbnail from stream for file {FileId}", fileNodeId);
            return null;
        }
    }

    private async Task<DateTime?> GenerateFromImageAsync(Guid fileNodeId, string storagePath, CancellationToken cancellationToken)
    {
        try
        {
            if (!await FitsPixelBudgetAsync(storagePath, cancellationToken))
            {
                _logger.LogWarning(
                    "Refusing to decode {Path} for a thumbnail: the image exceeds the pixel budget.",
                    storagePath);
                return null;
            }

            using var image = await Image.LoadAsync(storagePath, cancellationToken);
            return await GenerateResizedThumbnailsAsync(fileNodeId, image, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to generate thumbnail for file {FileId}", fileNodeId);
            return null;
        }
    }

    /// <summary>
    /// Reads only the image header and rejects anything above <see cref="MaxDecodedPixels"/>.
    /// </summary>
    private static async Task<bool> FitsPixelBudgetAsync(string path, CancellationToken cancellationToken)
    {
        var info = await Image.IdentifyAsync(path, cancellationToken);
        return (long)info.Width * info.Height <= MaxDecodedPixels;
    }

    /// <summary>
    /// Reads only the image header and rejects anything above <see cref="MaxDecodedPixels"/>.
    /// A non-seekable stream cannot be rewound for the real decode, so it is left to the caller.
    /// </summary>
    private static async Task<bool> FitsPixelBudgetAsync(Stream stream, CancellationToken cancellationToken)
    {
        if (!stream.CanSeek)
        {
            return true;
        }

        var info = await Image.IdentifyAsync(stream, cancellationToken);
        stream.Position = 0;
        return (long)info.Width * info.Height <= MaxDecodedPixels;
    }

    private async Task GenerateFromVideoAsync(Guid fileNodeId, string storagePath, CancellationToken cancellationToken)
    {
        var tempFramePath = Path.Combine(Path.GetTempPath(), $"dnc-thumb-{Guid.CreateVersion7():N}.jpg");

        try
        {
            var extracted = await _videoFrameExtractor.TryExtractFrameAsync(storagePath, tempFramePath, cancellationToken);
            if (!extracted || !File.Exists(tempFramePath))
            {
                _logger.LogWarning("Failed to extract video frame for thumbnail generation: {Path}", storagePath);
                return;
            }

            using var image = await Image.LoadAsync(tempFramePath, cancellationToken);
            await GenerateResizedThumbnailsAsync(fileNodeId, image, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to generate video thumbnail for file {FileId}", fileNodeId);
        }
        finally
        {
            try
            {
                if (File.Exists(tempFramePath))
                {
                    File.Delete(tempFramePath);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not clean up temporary video frame: {Path}", tempFramePath);
            }
        }
    }

    private async Task GenerateFromPdfAsync(Guid fileNodeId, string storagePath, CancellationToken cancellationToken)
    {
        var tempPageImagePath = Path.Combine(Path.GetTempPath(), $"dnc-thumb-pdf-{Guid.CreateVersion7():N}.jpg");

        try
        {
            var rendered = await _pdfPageRenderer.TryRenderFirstPageAsync(storagePath, tempPageImagePath, cancellationToken);
            if (!rendered || !File.Exists(tempPageImagePath))
            {
                _logger.LogWarning("Failed to render PDF first page for thumbnail generation: {Path}", storagePath);
                return;
            }

            using var image = await Image.LoadAsync(tempPageImagePath, cancellationToken);
            await GenerateResizedThumbnailsAsync(fileNodeId, image, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to generate PDF thumbnail for file {FileId}", fileNodeId);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPageImagePath))
                {
                    File.Delete(tempPageImagePath);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not clean up temporary PDF render image: {Path}", tempPageImagePath);
            }
        }
    }

    private async Task<DateTime?> GenerateResizedThumbnailsAsync(Guid fileNodeId, Image image, CancellationToken cancellationToken)
    {
        // The image is already decoded, so reading the EXIF capture timestamp here is effectively free.
        var capturedAtUtc = ImageCaptureTimeReader.Read(image);

        foreach (ThumbnailSize size in Enum.GetValues<ThumbnailSize>())
        {
            var outputPath = BuildCachePath(fileNodeId, size);
            if (File.Exists(outputPath))
                continue;

            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

            var dim = (int)size;
            using var thumb = image.Clone(ctx => ctx.Resize(new ResizeOptions
            {
                Size = new Size(dim, dim),
                Mode = ResizeMode.Max
            }));

            await thumb.SaveAsJpegAsync(outputPath, cancellationToken);
            _logger.LogDebug("Generated {Size}px thumbnail for file {FileId}", dim, fileNodeId);
        }

        return capturedAtUtc;
    }

    /// <inheritdoc />
    public Task DeleteThumbnailsAsync(Guid fileNodeId, CancellationToken cancellationToken = default)
    {
        foreach (ThumbnailSize size in Enum.GetValues<ThumbnailSize>())
        {
            var path = BuildCachePath(fileNodeId, size);
            if (!File.Exists(path))
                continue;

            try
            {
                File.Delete(path);
                _logger.LogDebug("Deleted {Size}px thumbnail for file {FileId}", (int)size, fileNodeId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to delete thumbnail at {Path}", path);
            }
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Builds the cache file path for a specific node and size, using a two-char hex prefix
    /// subdirectory to avoid oversized flat directories.
    /// </summary>
    private string BuildCachePath(Guid fileNodeId, ThumbnailSize size)
    {
        var id = fileNodeId.ToString("N");
        var prefix = id[..2];
        return Path.Combine(_cacheRoot, prefix, $"{id}_{(int)size}.jpg");
    }
}
