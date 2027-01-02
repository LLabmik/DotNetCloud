namespace DotNetCloud.UI.Web.Services;

/// <summary>
/// An admin-only sidebar navigation entry.
/// </summary>
/// <param name="Label">Sidebar text.</param>
/// <param name="Href">Destination route.</param>
/// <param name="Emoji">
/// Legacy emoji glyph rendered as the icon when <paramref name="Icon"/> is not set.
/// </param>
/// <param name="Icon">Google Material Icons ligature name; takes precedence over <paramref name="Emoji"/>.</param>
/// <param name="Title">Tooltip and accessible name for the link.</param>
public sealed record AdminNavEntry(string Label, string Href, string? Emoji = null, string? Icon = null, string? Title = null)
{
    /// <summary>Gets the tooltip and accessible name (falls back to <see cref="Label"/>).</summary>
    public string AccessibleName => Title ?? Label;
}

/// <summary>
/// Admin-only sidebar entries rendered below the pinned Dashboard link.
/// </summary>
/// <remarks>
/// Ordered alphabetically by <see cref="AdminNavEntry.Label"/> so the admin section reads A→Z,
/// independently of the module list that follows it. Dashboard is deliberately absent: it is
/// pinned at the top of the admin section by the shell.
/// </remarks>
public static class AdminNavCatalog
{
    /// <summary>
    /// Gets the admin navigation entries in alphabetical label order (case-insensitive).
    /// </summary>
    public static IReadOnlyList<AdminNavEntry> Items { get; } = new AdminNavEntry[]
    {
        new("Backup", "/admin/backup", Emoji: "\U0001F4BE"),
        new("Broadcast", "/admin/broadcast", Icon: "campaign"),
        new("Chat", "/admin/chat", Icon: "chat", Title: "Chat Settings"),
        new("Collabora", "/admin/collabora", Icon: "edit_note", Title: "Collabora Settings"),
        new("Data Erasure", "/admin/erasure", Icon: "delete_sweep"),
        new("Command Console", "/admin/cli", Icon: "terminal", Title: "DotNetCloud Command Console"),
        new("Email Notifications", "/admin/email-notifications", Icon: "forward_to_inbox"),
        new("File Settings", "/admin/files", Icon: "history"),
        new("Groups", "/admin/groups", Emoji: "\U0001F9E9"),
        new("Health", "/admin/health", Emoji: "\U0001F49A"),
        new("Module Store", "/admin/store", Icon: "extension"),
        new("Modules", "/admin/modules", Emoji: "\U0001F4E6"),
        new("Organizations", "/admin/organizations", Emoji: "\U0001F3E2"),
        new("Search", "/admin/search", Emoji: "\U0001F50D"),
        new("Settings", "/admin/settings", Emoji: "\u2699"),
        new("Shared Folders", "/admin/files/shared-folders", Emoji: "\U0001F5C2"),
        new("Sync Devices", "/admin/sync-devices", Emoji: "\U0001F504"),
        new("System", "/admin/system", Icon: "speed"),
        new("Updates", "/admin/updates", Emoji: "\u2B06"),
        new("Users", "/admin/users", Emoji: "\U0001F465"),
        new("Video", "/admin/video", Emoji: "\U0001F3AC", Title: "Video Settings"),
    }
    .OrderBy(entry => entry.Label, StringComparer.OrdinalIgnoreCase)
    .ToArray();
}
