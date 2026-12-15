using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Modules.Supervisor;
using DotNetCloud.Core.Modules.Ui;
using DotNetCloud.Core.Server.ModuleLoading;
using DotNetCloud.Core.Server.Proxy;
using Microsoft.EntityFrameworkCore;

namespace DotNetCloud.Core.Server.Services;

/// <summary>
/// Default core resolver for mobile direct-editing deep links.
/// </summary>
internal sealed class DirectEditingLinkResolver : IDirectEditingLinkResolver
{
    private readonly IModuleManifestRegistry _manifests;
    private readonly CoreDbContext _dbContext;
    private readonly ModuleFrameTicketService _frameTickets;
    private readonly IProcessSupervisor? _supervisor;

    /// <summary>Initializes a new instance of the <see cref="DirectEditingLinkResolver"/> class.</summary>
    public DirectEditingLinkResolver(
        IModuleManifestRegistry manifests,
        CoreDbContext dbContext,
        ModuleFrameTicketService frameTickets,
        IProcessSupervisor? supervisor = null)
    {
        _manifests = manifests;
        _dbContext = dbContext;
        _frameTickets = frameTickets;
        _supervisor = supervisor;
    }

    /// <inheritdoc />
    public async Task<DirectEditingLinkResult> ResolveAsync(
        Guid userId,
        string moduleId,
        string documentId,
        CancellationToken cancellationToken = default)
    {
        var status = await _dbContext.InstalledModules
            .AsNoTracking()
            .Where(module => module.ModuleId == moduleId)
            .Select(module => module.Status)
            .FirstOrDefaultAsync(cancellationToken);

        if (!string.Equals(status, "Enabled", StringComparison.OrdinalIgnoreCase))
        {
            return new DirectEditingLinkResult(DirectEditingLinkStatus.ModuleUnavailable, null);
        }

        var manifest = _manifests.GetManifest(moduleId);
        if (manifest?.Ui is null
            || !string.Equals(manifest.Ui.Type, "iframe", StringComparison.Ordinal))
        {
            return new DirectEditingLinkResult(DirectEditingLinkStatus.ModuleUnavailable, null);
        }

        if (_supervisor is not null)
        {
            var info = _supervisor.GetModuleInfo(moduleId);
            if (info is not null && info.Status != ModuleProcessStatus.Running)
            {
                return new DirectEditingLinkResult(DirectEditingLinkStatus.ModuleNotRunning, null);
            }
        }

        var handler = manifest.FileHandlers.FirstOrDefault(candidate => candidate.OpenPath.Length > 0);
        if (handler is null)
        {
            return new DirectEditingLinkResult(DirectEditingLinkStatus.NoEditorRoute, null);
        }

        string path;
        try
        {
            path = ModuleTemplatePath.Expand(handler.OpenPath, documentId);
        }
        catch (ArgumentException)
        {
            return new DirectEditingLinkResult(DirectEditingLinkStatus.InvalidDocument, null);
        }

        var url = ModuleAppUrls.EntryUrl(moduleId, path);
        if (url.Length == 0)
        {
            return new DirectEditingLinkResult(DirectEditingLinkStatus.NoEditorRoute, null);
        }

        var (ticket, expiresAt) = _frameTickets.IssueDirectEditing(userId, moduleId);
        var separator = url.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        var signedUrl = $"{url}{separator}dncTicket={Uri.EscapeDataString(ticket)}";

        return new DirectEditingLinkResult(
            DirectEditingLinkStatus.Available,
            new DirectEditingLink(
                signedUrl,
                expiresAt,
                moduleId,
                string.IsNullOrWhiteSpace(manifest.Name) ? moduleId : manifest.Name,
                documentId));
    }
}
