using DotNetCloud.Core.Errors;
using DotNetCloud.Modules.Photos.Services;
using DotNetCloud.Modules.Sdk.Api;
using Grpc.Core;
using GrpcStatus = Grpc.Core.StatusCode;
using Microsoft.AspNetCore.Mvc;

namespace DotNetCloud.Modules.Photos.Host.Controllers;

/// <summary>
/// Library Settings for the Photos UI: the user's scan sources, the folder picker and the scan that
/// indexes the library.
/// </summary>
/// <remarks>
/// <para>
/// The module never touches the Files module or the core's user settings itself. Source storage,
/// folder browsing (including the virtual <c>_DotNetCloud</c> admin shared mounts) and the scan all
/// live behind the core's <c>IMediaLibrary</c> capability, which derives "photos" from this host's
/// authenticated identity and enforces the user's <c>files:read</c> consent.
/// </para>
/// <para>
/// A missing <see cref="IDncModuleApi"/> means the host was not launched by the supervisor (a local
/// <c>dotnet run</c>), so the endpoints answer <c>503 MEDIA_LIBRARY_UNAVAILABLE</c> instead of
/// pretending the user has no sources.
/// </para>
/// </remarks>
[Route("api/v1/library")]
public class PhotoLibraryController : PhotosControllerBase
{
    private readonly IPhotoIndexingCallback _indexingCallback;
    private readonly IDncModuleApi? _coreApi;

    /// <summary>Initializes a new instance of the <see cref="PhotoLibraryController"/> class.</summary>
    /// <param name="indexingCallback">Reset/prune support for this module's own photo index.</param>
    /// <param name="coreApi">The core module API, or <see langword="null"/> outside the supervisor.</param>
    public PhotoLibraryController(
        IPhotoIndexingCallback indexingCallback,
        IDncModuleApi? coreApi = null)
    {
        _indexingCallback = indexingCallback;
        _coreApi = coreApi;
    }

    /// <summary>Gets the caller's persisted photo-library sources.</summary>
    [HttpGet("sources")]
    public Task<IActionResult> GetSourcesAsync() =>
        ExecuteLibraryAsync(async () =>
        {
            var core = RequireCoreApi();
            var sources = await core.GetMediaLibrarySourcesAsync(HttpContext.RequestAborted);
            return Ok(Envelope(sources.Select(ToDto).ToArray()));
        });

    /// <summary>Replaces the caller's photo-library sources.</summary>
    /// <param name="request">The full source list.</param>
    [HttpPut("sources")]
    public Task<IActionResult> SetSourcesAsync([FromBody] LibrarySourcesRequest request) =>
        ExecuteLibraryAsync(async () =>
        {
            ArgumentNullException.ThrowIfNull(request);
            var core = RequireCoreApi();

            var sources = (request.Sources ?? [])
                .Select(source => new DncMediaLibrarySource(
                    source.SourceKind ?? string.Empty,
                    source.FolderId,
                    source.SharedFolderId,
                    source.RelativePath,
                    source.DisplayPath ?? string.Empty,
                    source.DisplayName ?? string.Empty,
                    source.Enabled))
                .ToArray();

            var saved = await core.SetMediaLibrarySourcesAsync(sources, HttpContext.RequestAborted);
            return Ok(Envelope(new { saved }));
        });

    /// <summary>Lists one folder of the caller's files for the source picker.</summary>
    /// <param name="parentId">Folder to list; absent lists the user's root.</param>
    [HttpGet("folders")]
    public Task<IActionResult> ListFoldersAsync([FromQuery] string? parentId) =>
        ExecuteLibraryAsync(async () =>
        {
            var core = RequireCoreApi();
            var folders = await core.ListMediaLibraryFoldersAsync(parentId, HttpContext.RequestAborted);
            return Ok(Envelope(folders.Select(ToDto).ToArray()));
        });

    /// <summary>Gets one folder (owned or virtual) so the picker can create a source from it.</summary>
    /// <param name="folderId">The folder node.</param>
    [HttpGet("folders/{folderId}")]
    public Task<IActionResult> GetFolderAsync(string folderId) =>
        ExecuteLibraryAsync(async () =>
        {
            var core = RequireCoreApi();
            var folder = await core.GetMediaLibraryFolderAsync(folderId, HttpContext.RequestAborted);
            return folder is null
                ? NotFound(ErrorEnvelope("FOLDER_NOT_FOUND", "That folder is no longer available."))
                : Ok(Envelope(ToDto(folder)));
        });

    /// <summary>Starts a library scan (or joins the one already running).</summary>
    [HttpPost("scan")]
    public Task<IActionResult> StartScanAsync() =>
        ExecuteLibraryAsync(async () =>
        {
            var core = RequireCoreApi();
            var result = await core.StartMediaLibraryScanAsync(HttpContext.RequestAborted);
            return result.Success
                ? Ok(Envelope(new { scanId = result.ScanId }))
                : BadRequest(ErrorEnvelope("SCAN_NOT_STARTED", result.ErrorMessage ?? "The scan could not start."));
        });

    /// <summary>Polls one scan.</summary>
    /// <param name="scanId">The handle returned by <see cref="StartScanAsync"/>.</param>
    [HttpGet("scan/{scanId}")]
    public Task<IActionResult> GetScanStatusAsync(string scanId) =>
        ExecuteLibraryAsync(async () =>
        {
            var core = RequireCoreApi();
            var status = await core.GetMediaLibraryScanStatusAsync(scanId, HttpContext.RequestAborted);
            return status is null
                ? NotFound(ErrorEnvelope("SCAN_NOT_FOUND", "That scan is no longer available."))
                : Ok(Envelope(ToDto(status)));
        });

    /// <summary>Requests cancellation of one scan.</summary>
    /// <param name="scanId">The scan handle.</param>
    [HttpPost("scan/{scanId}/cancel")]
    public Task<IActionResult> CancelScanAsync(string scanId) =>
        ExecuteLibraryAsync(async () =>
        {
            var core = RequireCoreApi();
            var canceled = await core.CancelMediaLibraryScanAsync(scanId, HttpContext.RequestAborted);
            return Ok(Envelope(new { canceled }));
        });

    /// <summary>Counts library items that would be lost by removing a source.</summary>
    /// <param name="request">The sources that would remain.</param>
    [HttpPost("count-not-in-sources")]
    public Task<IActionResult> CountNotInSourcesAsync([FromBody] LibrarySourcesRequest request) =>
        ExecuteLibraryAsync(async () =>
        {
            ArgumentNullException.ThrowIfNull(request);
            var core = RequireCoreApi();

            var result = await core.CountMediaLibraryItemsNotInSourcesAsync(
                ToSdkSources(request), HttpContext.RequestAborted);

            return result.Success
                ? Ok(Envelope(new { count = result.Count }))
                : StatusCode(503, ErrorEnvelope(
                    "MEDIA_LIBRARY_UNAVAILABLE",
                    result.ErrorMessage ?? "The media library is temporarily unavailable."));
        });

    /// <summary>Removes items reachable only through sources that are no longer configured.</summary>
    /// <param name="request">The sources that remain.</param>
    [HttpPost("prune-not-in-sources")]
    public Task<IActionResult> PruneNotInSourcesAsync([FromBody] LibrarySourcesRequest request) =>
        ExecuteLibraryAsync(async () =>
        {
            ArgumentNullException.ThrowIfNull(request);
            var core = RequireCoreApi();

            var result = await core.PruneMediaLibraryItemsNotInSourcesAsync(
                ToSdkSources(request), HttpContext.RequestAborted);

            return result.Success
                ? Ok(Envelope(new { removed = result.Count }))
                : StatusCode(503, ErrorEnvelope(
                    "MEDIA_LIBRARY_UNAVAILABLE",
                    result.ErrorMessage ?? "The media library is temporarily unavailable."));
        });

    /// <summary>Deletes the caller's indexed photo metadata. The image files are not touched.</summary>
    [HttpPost("reset")]
    public Task<IActionResult> ResetCollectionAsync() =>
        ExecuteLibraryAsync(async () =>
        {
            var caller = GetAuthenticatedCaller();
            await _indexingCallback.ResetCollectionAsync(caller.UserId, HttpContext.RequestAborted);
            return Ok(Envelope(new { reset = true }));
        });

    private IDncModuleApi RequireCoreApi() =>
        _coreApi ?? throw new MediaLibraryUnavailableException();

    private static IReadOnlyList<DncMediaLibrarySource> ToSdkSources(LibrarySourcesRequest request) =>
        (request.Sources ?? [])
            .Select(source => new DncMediaLibrarySource(
                source.SourceKind ?? string.Empty,
                source.FolderId,
                source.SharedFolderId,
                source.RelativePath,
                source.DisplayPath ?? string.Empty,
                source.DisplayName ?? string.Empty,
                source.Enabled))
            .ToArray();

    private async Task<IActionResult> ExecuteLibraryAsync(Func<Task<IActionResult>> action)
    {
        try
        {
            // An anonymous probe must be answered 401 before the core is called.
            GetAuthenticatedCaller();
            return await action();
        }
        catch (MediaLibraryUnavailableException)
        {
            return StatusCode(503, ErrorEnvelope(
                "MEDIA_LIBRARY_UNAVAILABLE",
                "Library settings are unavailable because this host was not launched by the core."));
        }
        catch (RpcException ex) when (ex.StatusCode == GrpcStatus.PermissionDenied)
        {
            // A permission denial is only a missing-consent answer when the core says so. The core
            // also answers PermissionDenied when the module itself was never granted the capability
            // (CAP_NOT_GRANTED); reporting that as a consent request offered the user an approval
            // prompt that could never succeed, and the shell then failed to record it.
            var code = ex.Trailers.GetValue("error-code");

            if (!string.Equals(code, ErrorCodes.ModuleConsentRequired, StringComparison.Ordinal))
            {
                var deniedCode = string.IsNullOrWhiteSpace(code)
                    ? ErrorCodes.CapabilityNotGranted
                    : code;

                Response.Headers["error-code"] = deniedCode;
                return StatusCode(403, ErrorEnvelope(
                    deniedCode,
                    "This server has not granted Photos access to the media library. " +
                    "An administrator must approve the module's IMediaLibrary capability request."));
            }

            // Surface the scopes the user still has to approve, exactly as the shell's consent
            // prompt expects. The detail itself is not echoed: it names the user and scopes.
            var scopes = ex.Trailers.GetValue("consent-scopes");
            if (!string.IsNullOrWhiteSpace(scopes))
            {
                Response.Headers["consent-scopes"] = scopes;
            }

            Response.Headers["error-code"] = ErrorCodes.ModuleConsentRequired;
            return StatusCode(403, ErrorEnvelope(
                ErrorCodes.ModuleConsentRequired,
                "Permission is needed to read your files. Approve the request, then try again."));
        }
        catch (RpcException ex) when (ex.StatusCode is GrpcStatus.Unauthenticated)
        {
            return Unauthorized(ErrorEnvelope("UNAUTHENTICATED", "Authentication is required."));
        }
        catch (RpcException ex) when (ex.StatusCode is GrpcStatus.Unavailable or GrpcStatus.Unimplemented)
        {
            return StatusCode(503, ErrorEnvelope(
                "MEDIA_LIBRARY_UNAVAILABLE",
                "The media library is temporarily unavailable."));
        }
        catch (RpcException)
        {
            return StatusCode(500, ErrorEnvelope("LIBRARY_ERROR", "The library request failed."));
        }
    }

    private static LibrarySourceDto ToDto(DncMediaLibrarySource source) => new(
        source.SourceKind,
        source.FolderId,
        source.SharedFolderId,
        source.RelativePath,
        source.DisplayPath,
        source.DisplayName,
        source.Enabled);

    private static LibraryFolderDto ToDto(DncMediaLibraryFolder folder) => new(
        folder.Id,
        folder.Name,
        folder.NodeType,
        folder.IsVirtual,
        folder.VirtualSourceKind,
        folder.VirtualSourceId,
        folder.VirtualRelativePath,
        folder.IconName);

    private static LibraryScanStatusDto ToDto(DncMediaScanStatus status) => new(
        status.ScanId,
        status.Running,
        status.Canceled,
        status.Failed,
        status.ErrorMessage,
        status.Phase,
        status.CurrentFile,
        status.FilesDiscovered,
        status.FilesProcessed,
        status.TotalFiles,
        status.Imported,
        status.FailedCount,
        status.Removed,
        status.TotalFound,
        status.Skipped,
        status.PercentComplete);

    private sealed class MediaLibraryUnavailableException : Exception
    {
    }
}

/// <summary>One persisted library source, as the UI exchanges it.</summary>
/// <param name="SourceKind"><c>OwnedFileNode</c> or <c>SharedMount</c>.</param>
/// <param name="FolderId">Owned folder id; empty for the user's root or a shared mount.</param>
/// <param name="SharedFolderId">Admin shared-folder id for a shared mount.</param>
/// <param name="RelativePath">Path inside an admin shared folder; empty at its root.</param>
/// <param name="DisplayPath">User-facing path.</param>
/// <param name="DisplayName">User-facing name.</param>
/// <param name="Enabled">Whether the source participates in scans.</param>
public sealed record LibrarySourceDto(
    string? SourceKind,
    string? FolderId,
    string? SharedFolderId,
    string? RelativePath,
    string? DisplayPath,
    string? DisplayName,
    bool Enabled);

/// <summary>Body carrying a full source list.</summary>
/// <param name="Sources">The sources.</param>
public sealed record LibrarySourcesRequest(List<LibrarySourceDto>? Sources);

/// <summary>One folder offered by the source picker.</summary>
/// <param name="Id">The folder node id.</param>
/// <param name="Name">Display name.</param>
/// <param name="NodeType">Node type, <c>Folder</c> for pickable entries.</param>
/// <param name="IsVirtual">Whether the node is synthetic.</param>
/// <param name="VirtualSourceKind">Virtual source discriminator.</param>
/// <param name="VirtualSourceId">Stable virtual source id.</param>
/// <param name="VirtualRelativePath">Path inside the virtual source.</param>
/// <param name="IconName">Suggested Material icon.</param>
public sealed record LibraryFolderDto(
    string? Id,
    string? Name,
    string? NodeType,
    bool IsVirtual,
    string? VirtualSourceKind,
    string? VirtualSourceId,
    string? VirtualRelativePath,
    string? IconName);

/// <summary>Live and final state of one library scan.</summary>
/// <param name="ScanId">The poll handle.</param>
/// <param name="Running">Whether the scan is still working.</param>
/// <param name="Canceled">Whether it was cancelled.</param>
/// <param name="Failed">Whether it failed.</param>
/// <param name="ErrorMessage">A caller-safe reason when <paramref name="Failed"/> is set.</param>
/// <param name="Phase">Current phase.</param>
/// <param name="CurrentFile">File being indexed, when known.</param>
/// <param name="FilesDiscovered">Files found during discovery.</param>
/// <param name="FilesProcessed">Files processed.</param>
/// <param name="TotalFiles">Files scheduled for indexing.</param>
/// <param name="Imported">Files imported.</param>
/// <param name="FailedCount">Files that failed.</param>
/// <param name="Removed">Items removed because their files are gone.</param>
/// <param name="TotalFound">Total candidates found.</param>
/// <param name="Skipped">Candidates already indexed.</param>
/// <param name="PercentComplete">Progress, 0–100.</param>
public sealed record LibraryScanStatusDto(
    string ScanId,
    bool Running,
    bool Canceled,
    bool Failed,
    string? ErrorMessage,
    string? Phase,
    string? CurrentFile,
    int FilesDiscovered,
    int FilesProcessed,
    int TotalFiles,
    int Imported,
    int FailedCount,
    int Removed,
    int TotalFound,
    int Skipped,
    int PercentComplete);
