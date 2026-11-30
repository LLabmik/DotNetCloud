using DotNetCloud.Core.DTOs.Media;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Server.Grpc.ModuleAccess;
using DotNetCloud.Core.Services;
using DotNetCloud.Core.Services.ModuleApis;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;

namespace DotNetCloud.Core.Server.Services;

/// <summary>
/// The core half of the <c>IMediaLibrary</c> capability: it reads and writes a user's scan sources
/// in the shared <c>media-library</c> settings and brokers browsing and scanning to the Files module
/// and the media scanner.
/// </summary>
/// <remarks>
/// <para>
/// The module never names a media type. The core derives it from the authenticated module id, so the
/// Photos module can only reach the user's photo sources even if it sends a crafted request.
/// </para>
/// <para>
/// Calls that read the user's file tree (the picker, counting, pruning and scanning) additionally
/// need the user's <c>files:read</c> consent; reading or replacing the source list itself does not,
/// because it only touches the user's own settings.
/// </para>
/// </remarks>
internal sealed class ModuleMediaLibraryService
{
    private static readonly IReadOnlyDictionary<string, (string MediaType, string ScanType)> ModuleMediaTypes =
        new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
        {
            ["dotnetcloud.photos"] = ("photos", "Photos"),
            ["dotnetcloud.music"] = ("music", "Music"),
            ["dotnetcloud.video"] = ("video", "Video"),
        };

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ModuleConsentPolicy _consentPolicy;
    private readonly MediaLibraryScanCoordinator _scans;

    /// <summary>Initializes a new instance of the <see cref="ModuleMediaLibraryService"/> class.</summary>
    /// <param name="scopeFactory">Scope factory for the scoped settings, files and scanner services.</param>
    /// <param name="consentPolicy">Consent policy for the <c>files:read</c> scope.</param>
    /// <param name="scans">Coordinator that owns the running scans.</param>
    public ModuleMediaLibraryService(
        IServiceScopeFactory scopeFactory,
        ModuleConsentPolicy consentPolicy,
        MediaLibraryScanCoordinator scans)
    {
        _scopeFactory = scopeFactory;
        _consentPolicy = consentPolicy;
        _scans = scans;
    }

    /// <summary>Resolves the media type a module owns.</summary>
    /// <param name="moduleId">The authenticated module id.</param>
    /// <param name="mediaType">The settings media type (for example <c>photos</c>).</param>
    /// <param name="scanType">The scanner media type (for example <c>Photos</c>).</param>
    /// <returns><see langword="true"/> when the module is a media module.</returns>
    public static bool TryResolveMediaType(string moduleId, out string mediaType, out string scanType)
    {
        if (ModuleMediaTypes.TryGetValue(moduleId, out var resolved))
        {
            mediaType = resolved.MediaType;
            scanType = resolved.ScanType;
            return true;
        }

        mediaType = string.Empty;
        scanType = string.Empty;
        return false;
    }

    /// <summary>Requires the acting user's <c>files:read</c> consent for this module.</summary>
    /// <param name="moduleId">The authenticated module.</param>
    /// <param name="userId">The acting user.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task RequireFileConsentAsync(string moduleId, Guid userId, CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty)
        {
            throw new RpcException(new Status(
                StatusCode.Unauthenticated,
                "Media library access needs a verified end-user identity; this call carries none."));
        }

        var missing = await _consentPolicy.GetMissingConsentScopesAsync(
            moduleId,
            userId,
            [ModuleScopes.FilesRead],
            cancellationToken);

        if (missing.Count > 0)
        {
            throw ModuleConsentPolicy.CreateConsentRequiredException(missing);
        }
    }

    /// <summary>Loads the acting user's persisted scan sources.</summary>
    /// <param name="mediaType">The module's media type.</param>
    /// <param name="userId">The acting user.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The sources, in persisted order.</returns>
    public async Task<IReadOnlyList<MediaLibrarySource>> GetSourcesAsync(
        string mediaType,
        Guid userId,
        CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<IUserSettingsService>();
        return await MediaLibrarySourceSettings.LoadSourcesAsync(settings, userId, mediaType);
    }

    /// <summary>Replaces the acting user's persisted scan sources.</summary>
    /// <param name="mediaType">The module's media type.</param>
    /// <param name="userId">The acting user.</param>
    /// <param name="sources">The new source list.</param>
    /// <returns>A task that completes when the list is stored.</returns>
    public async Task SetSourcesAsync(
        string mediaType,
        Guid userId,
        IReadOnlyList<MediaLibrarySource> sources)
    {
        using var scope = _scopeFactory.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<IUserSettingsService>();
        await MediaLibrarySourceSettings.SaveSourcesAsync(
            settings,
            userId,
            mediaType,
            sources,
            $"{mediaType} library scan sources");
    }

    /// <summary>Lists the folders the source picker may offer.</summary>
    /// <param name="userId">The acting user.</param>
    /// <param name="parentId">The folder to list, or <see langword="null"/> for the user's root.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The folder listing.</returns>
    public async Task<MediaFolderListResult> ListFoldersAsync(
        Guid userId,
        Guid? parentId,
        CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var files = scope.ServiceProvider.GetRequiredService<IFilesApiClient>();
        return await files.ListMediaFoldersAsync(userId, parentId, cancellationToken);
    }

    /// <summary>Resolves one folder for the source picker.</summary>
    /// <param name="userId">The acting user.</param>
    /// <param name="folderId">The folder node.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The folder.</returns>
    public async Task<MediaFolderResult> GetFolderAsync(
        Guid userId,
        Guid folderId,
        CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var files = scope.ServiceProvider.GetRequiredService<IFilesApiClient>();
        return await files.GetMediaFolderAsync(userId, folderId, cancellationToken);
    }

    /// <summary>Starts (or joins) a scan for the acting user.</summary>
    /// <param name="moduleId">The authenticated module.</param>
    /// <param name="scanType">The scanner media type.</param>
    /// <param name="userId">The acting user.</param>
    /// <param name="sources">The sources to scan.</param>
    /// <returns>The scan handle.</returns>
    public Guid StartScan(string moduleId, string scanType, Guid userId, IReadOnlyList<MediaLibrarySource> sources) =>
        _scans.Start(moduleId, scanType, userId, sources);

    /// <summary>Gets the status of one scan owned by this module and user.</summary>
    /// <param name="moduleId">The authenticated module.</param>
    /// <param name="userId">The acting user.</param>
    /// <param name="scanId">The scan handle.</param>
    /// <returns>The snapshot, or <see langword="null"/> when unknown.</returns>
    public MediaScanStatusSnapshot? GetScanStatus(string moduleId, Guid userId, Guid scanId) =>
        _scans.GetStatus(moduleId, userId, scanId);

    /// <summary>Requests cancellation of one scan owned by this module and user.</summary>
    /// <param name="moduleId">The authenticated module.</param>
    /// <param name="userId">The acting user.</param>
    /// <param name="scanId">The scan handle.</param>
    /// <returns><see langword="true"/> when the handle matched.</returns>
    public bool CancelScan(string moduleId, Guid userId, Guid scanId) =>
        _scans.Cancel(moduleId, userId, scanId);

    /// <summary>Counts indexed items that would be unreachable under the supplied sources.</summary>
    /// <param name="sources">The sources that would remain.</param>
    /// <param name="userId">The acting user.</param>
    /// <param name="scanType">The scanner media type.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The count, or a caller-safe error.</returns>
    public async Task<(int Count, string? ErrorMessage)> CountNotInSourcesAsync(
        IReadOnlyCollection<MediaLibrarySource> sources,
        Guid userId,
        string scanType,
        CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var scanner = scope.ServiceProvider.GetRequiredService<IMediaLibraryScanner>();
            var count = await scanner.CountLibraryItemsNotInSourcesAsync(sources, userId, scanType, cancellationToken);
            return (count, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return (0, "The media library is temporarily unavailable.");
        }
    }

    /// <summary>Removes indexed items that are reachable only through removed sources.</summary>
    /// <param name="sources">The sources that remain.</param>
    /// <param name="userId">The acting user.</param>
    /// <param name="scanType">The scanner media type.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The removed count, or a caller-safe error.</returns>
    public async Task<(int Removed, string? ErrorMessage)> PruneNotInSourcesAsync(
        IReadOnlyCollection<MediaLibrarySource> sources,
        Guid userId,
        string scanType,
        CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var scanner = scope.ServiceProvider.GetRequiredService<IMediaLibraryScanner>();
            var removed = await scanner.RemoveLibraryItemsNotInSourcesAsync(sources, userId, scanType, cancellationToken);
            return (removed, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return (0, "The media library is temporarily unavailable.");
        }
    }
}
