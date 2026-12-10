using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.UI.Web.Services;

/// <summary>
/// Manages dynamic module UI registration for the Blazor shell.
/// Modules register their navigation items and page components here.
/// </summary>
/// <remarks>
/// The registry is a singleton written by two background services
/// (<c>ModuleUiRegistrationHostedService</c> and <c>ModuleAppRegistrationHostedService</c>) and
/// read by Blazor render threads. Every mutation therefore takes a gate and every read returns a
/// snapshot: an unsynchronised <see cref="UnregisterModule"/> once threw
/// "Collection was modified" while the other service was registering a page, which killed the
/// app-registration loop and silently removed the navigation entries of every iframe module
/// (AI, Bookmarks, Email, Music) until the next restart.
/// </remarks>
public sealed class ModuleUiRegistry
{
    private readonly object _gate = new();
    private readonly List<ModuleNavItem> _navItems = [];
    private readonly Dictionary<string, Type> _modulePages = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ModuleAppDescriptor> _apps = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILogger<ModuleUiRegistry>? _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ModuleUiRegistry"/> class.
    /// </summary>
    /// <param name="logger">Optional logger; the registry works without one.</param>
    public ModuleUiRegistry(ILogger<ModuleUiRegistry>? logger = null) => _logger = logger;

    /// <summary>
    /// Raised when the registry changes.
    /// </summary>
    public event Action? OnChange;

    /// <summary>
    /// Notifies subscribers, isolating every handler.
    /// </summary>
    /// <remarks>
    /// A subscriber that throws must never abort the mutation that raised the event: the write has
    /// already been applied, and the caller is usually a background reconciler whose remaining work
    /// (registering the new descriptor) would otherwise be skipped. That happened live when a
    /// component subscribed <c>StateHasChanged</c> directly and the event arrived off the dispatcher.
    /// </remarks>
    private void NotifyChanged()
    {
        if (OnChange is not { } handlers)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList().Cast<Action>())
        {
            try
            {
                handler();
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "A module UI registry subscriber failed to be notified; the registration itself is complete.");
            }
        }
    }

    /// <summary>
    /// Gets a snapshot of the registered navigation items from all modules.
    /// </summary>
    public IReadOnlyList<ModuleNavItem> NavItems
    {
        get
        {
            lock (_gate)
            {
                return _navItems.ToArray();
            }
        }
    }

    /// <summary>
    /// Gets a snapshot of the iframe-hosted module apps registered from their manifests.
    /// </summary>
    public IReadOnlyCollection<ModuleAppDescriptor> Apps
    {
        get
        {
            lock (_gate)
            {
                return _apps.Values.ToArray();
            }
        }
    }

    /// <summary>
    /// Registers (or re-registers, idempotently) a navigation item for a module.
    /// </summary>
    /// <param name="moduleId">The module identifier.</param>
    /// <param name="label">Display label in the sidebar.</param>
    /// <param name="href">Navigation URL.</param>
    /// <param name="icon">
    /// A Google Material Icons ligature name (for example <c>folder</c>). Never an emoji: the shell
    /// renders it through <c>MaterialIcon</c>.
    /// </param>
    /// <param name="sortOrder">
    /// Legacy ordering hint, retained on <see cref="ModuleNavItem"/>; the shell sidebar always
    /// renders modules alphabetically by label.
    /// </param>
    /// <remarks>
    /// The navigation list is kept in alphabetical label order regardless of registration order or
    /// <paramref name="sortOrder"/>, so the sidebar reads A→Z for every user.
    /// </remarks>
    public void RegisterNavItem(string moduleId, string label, string href, string icon, int sortOrder = 100)
    {
        lock (_gate)
        {
            _navItems.RemoveAll(n => n.ModuleId == moduleId && string.Equals(n.Href, href, StringComparison.OrdinalIgnoreCase));
            _navItems.Add(new ModuleNavItem(moduleId, label, href, icon, sortOrder));
            _navItems.Sort(CompareNavItems);
        }

        NotifyChanged();
    }

    /// <summary>
    /// Orders navigation items alphabetically by label (case-insensitive), falling back to the
    /// module id so the order stays deterministic when two modules share a label.
    /// </summary>
    private static int CompareNavItems(ModuleNavItem a, ModuleNavItem b)
    {
        var byLabel = string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase);
        return byLabel != 0 ? byLabel : string.CompareOrdinal(a.ModuleId, b.ModuleId);
    }

    /// <summary>
    /// Registers a Blazor page component type for a module.
    /// </summary>
    /// <param name="routeKey">A route key such as "files.browser".</param>
    /// <param name="componentType">The Razor component type to render.</param>
    public void RegisterPage(string routeKey, Type componentType)
    {
        ArgumentNullException.ThrowIfNull(componentType);

        lock (_gate)
        {
            _modulePages[routeKey] = componentType;
        }

        NotifyChanged();
    }

    /// <summary>
    /// Registers (or replaces, idempotently) an iframe-hosted module app.
    /// </summary>
    /// <param name="app">The descriptor read from the module's v2 manifest.</param>
    public void RegisterApp(ModuleAppDescriptor app)
    {
        ArgumentNullException.ThrowIfNull(app);

        lock (_gate)
        {
            _apps[app.ModuleId] = app;
        }

        NotifyChanged();
    }

    /// <summary>
    /// Gets the iframe app descriptor for a module, or <see langword="null"/> when the module does
    /// not host an iframe UI.
    /// </summary>
    /// <param name="moduleId">The module identifier.</param>
    /// <returns>The descriptor, or <see langword="null"/>.</returns>
    public ModuleAppDescriptor? GetApp(string moduleId)
    {
        if (string.IsNullOrWhiteSpace(moduleId))
        {
            return null;
        }

        lock (_gate)
        {
            return _apps.TryGetValue(moduleId, out var app) ? app : null;
        }
    }

    /// <summary>
    /// Gets a registered module page component type, or null if not found.
    /// </summary>
    /// <param name="routeKey">The route key.</param>
    /// <returns>The component type, or <see langword="null"/>.</returns>
    public Type? GetPage(string routeKey)
    {
        lock (_gate)
        {
            _modulePages.TryGetValue(routeKey, out var type);
            return type;
        }
    }

    /// <summary>
    /// Removes all registrations for a specific module.
    /// </summary>
    /// <param name="moduleId">The module identifier.</param>
    public void UnregisterModule(string moduleId)
    {
        lock (_gate)
        {
            _navItems.RemoveAll(n => n.ModuleId == moduleId);
            _apps.Remove(moduleId);

            // Snapshot the keys first: removing while enumerating the dictionary throws.
            var keysToRemove = _modulePages
                .Where(kv => kv.Key.StartsWith(moduleId + ".", StringComparison.OrdinalIgnoreCase))
                .Select(kv => kv.Key)
                .ToArray();

            foreach (var key in keysToRemove)
            {
                _modulePages.Remove(key);
            }
        }

        NotifyChanged();
    }
}

/// <summary>
/// Represents a navigation item registered by a module.
/// </summary>
/// <param name="ModuleId">The owning module id.</param>
/// <param name="Label">Display label.</param>
/// <param name="Href">Navigation URL.</param>
/// <param name="Icon">Material Icons ligature name (never an emoji).</param>
/// <param name="SortOrder">Legacy ordering hint; the sidebar always renders items alphabetically by <paramref name="Label"/>.</param>
public sealed record ModuleNavItem(
    string ModuleId,
    string Label,
    string Href,
    string Icon,
    int SortOrder);

/// <summary>
/// Describes a module UI hosted by the module's own process and framed by the core.
/// </summary>
/// <param name="ModuleId">The module id (reverse-DNS, e.g. <c>org.example.customapp</c>).</param>
/// <param name="Title">Display title from the manifest.</param>
/// <param name="BasePath">Proxy base path, e.g. <c>/apps/org.example.customapp</c>.</param>
/// <param name="EntryPath">Normalized manifest <c>ui.entryPath</c> (always rooted).</param>
/// <param name="SortOrder">Sort order (lower values appear first).</param>
public sealed record ModuleAppDescriptor(
    string ModuleId,
    string Title,
    string BasePath,
    string EntryPath,
    int SortOrder = 100)
{
    /// <summary>
    /// Gets the site-relative URL the iframe loads.
    /// </summary>
    public string EntryUrl => EntryPath == "/" ? BasePath + "/" : BasePath + EntryPath;
}
