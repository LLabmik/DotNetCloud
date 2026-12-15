namespace DotNetCloud.Core.Modules.Ui;

/// <summary>Outcome status for a mobile direct-editing link request.</summary>
public enum DirectEditingLinkStatus
{
    /// <summary>A signed editor URL was produced.</summary>
    Available,

    /// <summary>The module is not installed, is disabled, or has no iframe UI.</summary>
    ModuleUnavailable,

    /// <summary>The module process is not running yet.</summary>
    ModuleNotRunning,

    /// <summary>The module manifest does not declare a file-handler open route.</summary>
    NoEditorRoute,

    /// <summary>The supplied document id cannot be expanded into the route template.</summary>
    InvalidDocument,
}

/// <summary>A short-lived signed module editor URL for mobile direct editing.</summary>
/// <param name="Url">Site-relative module URL including the frame ticket.</param>
/// <param name="ExpiresAtUtc">When the frame ticket expires.</param>
/// <param name="ModuleId">The module id.</param>
/// <param name="ModuleName">Human-readable module name.</param>
/// <param name="DocumentId">The module document / external id.</param>
public sealed record DirectEditingLink(
    string Url,
    DateTimeOffset ExpiresAtUtc,
    string ModuleId,
    string ModuleName,
    string DocumentId);

/// <summary>Result of resolving a direct-editing link.</summary>
/// <param name="Status">The outcome status.</param>
/// <param name="Link">The resolved link when <paramref name="Status"/> is <see cref="DirectEditingLinkStatus.Available"/>.</param>
public sealed record DirectEditingLinkResult(DirectEditingLinkStatus Status, DirectEditingLink? Link);

/// <summary>
/// Resolves a short-lived signed module editor URL for a mobile direct-editing request.
/// </summary>
/// <remarks>
/// Option 1 only: the URL opens the module's existing WebAssembly editor in an in-app webview with
/// the frame bridge. Offline editing is not offered.
/// </remarks>
public interface IDirectEditingLinkResolver
{
    /// <summary>Resolves an editor link for one module document.</summary>
    /// <param name="userId">The authenticated user opening the editor.</param>
    /// <param name="moduleId">The module id.</param>
    /// <param name="documentId">The module document / external id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The result.</returns>
    Task<DirectEditingLinkResult> ResolveAsync(
        Guid userId,
        string moduleId,
        string documentId,
        CancellationToken cancellationToken = default);
}
