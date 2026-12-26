using DotNetCloud.Core.Constants;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Modules.Store;
using DotNetCloud.UI.Web.Client.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using DotNetCloud.UI.Shared.Services;

namespace DotNetCloud.UI.Web.Client.Pages.Admin;

/// <summary>
/// Code-behind for the admin module store page: upload a <c>.dncpkg</c>, review what it asks for,
/// then install it.
/// </summary>
/// <remarks>
/// The review is deliberately a two-step flow. "Install" sends back the hash and the exact
/// capability and scope lists the review displayed; the server refuses a package whose bytes changed
/// or whose manifest requests anything the administrator did not see.
/// </remarks>
public partial class Store : ComponentBase
{
    /// <summary>Matches the server's upload limit for a package.</summary>
    private const long MaxUploadBytes = 512L * 1024 * 1024;

    private static string StoreIndexUrl => SystemSettingKeys.ModuleStoreIndexUrlDefault;

    [Inject]
    private DotNetCloudApiClient Api { get; set; } = default!;

    [Inject]
    private ToastService Toast { get; set; } = default!;

    private bool _loadingCatalogue = true;
    private bool _inspecting;
    private bool _installing;
    private bool _acknowledged;
    private bool _unverifiedAcknowledged;

    private IBrowserFile? _selectedFile;
    private ModulePackageReviewDto? _review;
    private ModuleInstallResultDto? _result;
    private IReadOnlyList<ModuleStoreCatalogueEntry> _catalogue = [];
    private IReadOnlyList<ModuleRevocationWarningDto> _warnings = [];
    private string? _catalogueError;

    /// <summary>Module ids whose full version list is expanded in the catalogue table.</summary>
    private readonly HashSet<string> _expandedModules = new(StringComparer.Ordinal);

    /// <summary>The store package the current review belongs to, when it came from the catalogue.</summary>
    private string? _storeModuleId;

    /// <summary>The store version being reviewed or installed.</summary>
    private string? _storeVersion;

    private string ReviewTitle =>
        string.Join(' ', new[] { _review?.Name, _review?.Version }.Where(part => !string.IsNullOrWhiteSpace(part)));

    private string SignatureLabel => _review switch
    {
        null => "unknown",
        { IsSigned: false } => "unsigned",
        { IsSignedByTrustedKey: true } when string.Equals(_review.TrustSource, "store-approved", StringComparison.Ordinal)
            => $"signed ({_review.KeyId}) · store-approved",
        { IsSignedByTrustedKey: true } => $"signed ({_review.KeyId})",
        _ => $"untrusted key ({_review.KeyId})",
    };

    /// <summary>Both approvals are required, and a structurally invalid package is never installable.</summary>
    private bool CanInstall =>
        !_installing
        && _review is not null
        && _review.IsStructurallyValid
        && _acknowledged
        && (_review.IsSignedByTrustedKey || _unverifiedAcknowledged);

    /// <summary>The CSS badge variant for a store trust tier.</summary>
    /// <param name="tier">The catalogue value.</param>
    /// <returns>A badge variant name.</returns>
    private static string TrustVariant(string? tier) => ModuleStoreTrustTiers.Parse(tier) switch
    {
        ModuleStoreTrustTier.Official => "success",
        ModuleStoreTrustTier.VerifiedPublisher => "primary",
        ModuleStoreTrustTier.Community => "warning",
        _ => "danger",
    };

    /// <summary>The operator-facing label for a store trust tier.</summary>
    /// <param name="tier">The catalogue value.</param>
    /// <returns>A short label.</returns>
    private static string TrustLabel(string? tier) => ModuleStoreTrustTiers.Parse(tier).ToDisplayName();

    /// <summary>Whether the tier needs an explicit reviewer warning.</summary>
    /// <param name="tier">The catalogue value.</param>
    /// <returns><see langword="true"/> for the community tier.</returns>
    private static bool IsCommunityTier(string? tier) =>
        ModuleStoreTrustTiers.Parse(tier) == ModuleStoreTrustTier.Community;

    /// <summary>The CSS badge variant for a withdrawal severity.</summary>
    /// <param name="severity">The severity reported by the store.</param>
    /// <returns>A badge variant name.</returns>
    private static string SeverityVariant(string? severity) => severity switch
    {
        "security" => "danger",
        "unlisted" => "danger",
        "deprecation" => "warning",
        _ => "warning",
    };

    /// <summary>The operator-facing label for a withdrawal severity.</summary>
    /// <param name="severity">The severity reported by the store.</param>
    /// <returns>A short label.</returns>
    private static string SeverityLabel(string? severity) => severity switch
    {
        "security" => "Security",
        "unlisted" => "No longer published",
        "deprecation" => "Deprecated",
        _ => "Withdrawn",
    };

    /// <inheritdoc/>
    protected override async Task OnInitializedAsync()
    {
        await LoadCatalogueAsync();
    }

    private async Task LoadCatalogueAsync()
    {
        _loadingCatalogue = true;
        _catalogueError = null;

        try
        {
            var packages = await Api.ListStorePackagesAsync();
            _catalogue = ModuleStoreCatalogue.GroupByModule(packages);
            _warnings = await Api.ListRevocationWarningsAsync();

            var knownModules = _catalogue.Select(entry => entry.ModuleId).ToHashSet(StringComparer.Ordinal);
            _expandedModules.RemoveWhere(moduleId => !knownModules.Contains(moduleId));
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException
                                       or TaskCanceledException or InvalidOperationException)
        {
            _catalogue = [];
            _catalogueError = ex.Message;
        }
        finally
        {
            _loadingCatalogue = false;
        }
    }

    /// <summary>Whether the catalogue row for a module is showing all of its versions.</summary>
    /// <param name="moduleId">The module id.</param>
    /// <returns><see langword="true"/> when the version list is expanded.</returns>
    private bool IsVersionsExpanded(string moduleId) => _expandedModules.Contains(moduleId);

    /// <summary>Whether a catalogue package is the version already installed on this server.</summary>
    /// <param name="package">The listed package.</param>
    /// <returns><see langword="true"/> when the store has nothing newer to offer for that row.</returns>
    private static bool IsInstalled(ModuleStorePackageDto package) =>
        package.InstalledVersion is not null
        && string.Equals(package.InstalledVersion, package.Version, StringComparison.Ordinal);

    /// <summary>Shows or hides every version the store lists for one module.</summary>
    /// <param name="moduleId">The module id.</param>
    private void ToggleVersions(string moduleId)
    {
        if (!_expandedModules.Remove(moduleId))
        {
            _expandedModules.Add(moduleId);
        }
    }

    private async Task OnFileSelected(InputFileChangeEventArgs args)
    {
        _result = null;
        _review = null;
        _acknowledged = false;
        _unverifiedAcknowledged = false;
        _storeModuleId = null;
        _storeVersion = null;
        _selectedFile = args.File;

        if (_selectedFile.Size > MaxUploadBytes)
        {
            Toast.ShowError("The package is larger than the 512 MB limit.");
            _selectedFile = null;
            return;
        }

        _inspecting = true;

        try
        {
            await using var stream = _selectedFile.OpenReadStream(MaxUploadBytes);
            _review = await Api.InspectModulePackageAsync(stream, _selectedFile.Name);

            if (_review is null)
            {
                Toast.ShowError("The server could not read the package.");
                _selectedFile = null;
            }
            else if (!_review.IsStructurallyValid)
            {
                Toast.ShowError("The package failed verification. See the findings below.");
            }
            else if (!_review.IsSignedByTrustedKey)
            {
                Toast.ShowWarning("The package is not signed by a key this server trusts.");
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            Toast.ShowError($"Could not read the file: {ex.Message}");
            _selectedFile = null;
        }
        finally
        {
            _inspecting = false;
        }
    }

    private async Task InstallAsync()
    {
        var review = _review;
        var selectedFile = _selectedFile;

        if (review is null || (selectedFile is null && _storeModuleId is null))
        {
            return;
        }

        if (_storeModuleId is not null)
        {
            await InstallStorePackageAsync();
            return;
        }

        if (selectedFile is null)
        {
            return;
        }

        _installing = true;
        StateHasChanged();

        try
        {
            await using var stream = selectedFile.OpenReadStream(MaxUploadBytes);

            _result = await Api.InstallModulePackageAsync(
                stream,
                selectedFile.Name,
                new InstallModulePackageDto
                {
                    ExpectedSha256 = review.Sha256,
                    AcknowledgedCapabilities = review.Capabilities,
                    AcknowledgedScopes = review.UserConsentScopes,
                    AllowUnverified = !review.IsSignedByTrustedKey,
                    StartAfterInstall = true,
                });

            if (_result?.Success == true)
            {
                Toast.ShowSuccess($"Installed {@_result.ModuleId} {@_result.Version}.");
                _review = null;
                _selectedFile = null;
                _acknowledged = false;
                _unverifiedAcknowledged = false;
                await LoadCatalogueAsync();
            }
            else
            {
                Toast.ShowError(_result?.Error ?? "The install failed.");
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            Toast.ShowError($"Could not read the file: {ex.Message}");
        }
        finally
        {
            _installing = false;
        }
    }

    private void ClearAsync()
    {
        _review = null;
        _selectedFile = null;
        _result = null;
        _acknowledged = false;
        _unverifiedAcknowledged = false;
        _storeModuleId = null;
        _storeVersion = null;
    }

    /// <summary>
    /// Fetches a catalogue package and shows the same review the upload flow uses, so the approval
    /// (hash + exact capability and scope lists) is identical whichever way the bytes arrived.
    /// </summary>
    private Task ReviewStorePackageAsync(ModuleStorePackageDto package) =>
        ReviewStoreVersionAsync(package.ModuleId, package.Version);

    /// <summary>
    /// Fetches and reviews a specific store version. Used by the catalogue table and by the
    /// upgrade action on a withdrawn installed version.
    /// </summary>
    /// <param name="moduleId">The module id.</param>
    /// <param name="version">The version to review.</param>
    private async Task ReviewStoreVersionAsync(string moduleId, string? version)
    {
        _result = null;
        _review = null;
        _acknowledged = false;
        _unverifiedAcknowledged = false;
        _selectedFile = null;
        _storeModuleId = moduleId;
        _storeVersion = version;
        _inspecting = true;
        StateHasChanged();

        try
        {
            var result = await Api.InspectStorePackageAsync(moduleId, version);
            _review = result.Review;

            if (_review is null)
            {
                Toast.ShowError(result.Error ?? $"Could not fetch {moduleId} {version} from the store.");
                _storeModuleId = null;
                _storeVersion = null;
            }
            else if (!_review.IsStructurallyValid)
            {
                Toast.ShowError("The package failed verification. See the findings below.");
            }
            else if (!_review.IsSignedByTrustedKey)
            {
                Toast.ShowWarning("The package is not signed by a key this server trusts.");
            }
        }
        finally
        {
            _inspecting = false;
        }
    }

    private async Task InstallStorePackageAsync()
    {
        if (_review is null || _storeModuleId is null)
        {
            return;
        }

        _installing = true;
        StateHasChanged();

        try
        {
            _result = await Api.InstallStorePackageAsync(
                _storeModuleId,
                new InstallStorePackageDto
                {
                    Version = _storeVersion,
                    ExpectedSha256 = _review.Sha256,
                    AcknowledgedCapabilities = _review.Capabilities,
                    AcknowledgedScopes = _review.UserConsentScopes,
                    AllowUnverified = !_review.IsSignedByTrustedKey,
                    StartAfterInstall = true,
                });

            if (_result?.Success == true)
            {
                Toast.ShowSuccess($"Installed {@_result.ModuleId} {@_result.Version}.");
                _review = null;
                _storeModuleId = null;
                _storeVersion = null;
                _acknowledged = false;
                _unverifiedAcknowledged = false;
                await LoadCatalogueAsync();
            }
            else
            {
                Toast.ShowError(_result?.Error ?? "The install failed.");
            }
        }
        finally
        {
            _installing = false;
        }
    }
}
