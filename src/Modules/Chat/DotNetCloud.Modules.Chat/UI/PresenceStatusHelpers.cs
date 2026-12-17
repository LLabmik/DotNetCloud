using DotNetCloud.Core.DTOs;

namespace DotNetCloud.Modules.Chat.UI;

/// <summary>
/// Shared 4-state presence display helpers used across chat UI presence indicators
/// (DM sidebar dots, DM thread header, member list rows).
/// </summary>
/// <remarks>
/// Status strings are the canonical presence names ("Online", "Away", "DoNotDisturb",
/// "Offline") produced by <see cref="ToStatusString(PresenceState)"/> and carried on
/// <c>PresenceDto.Status</c> / <c>ChannelViewModel.PresenceStatus</c> / member status.
/// Anything unrecognized (null, empty, whitespace, legacy values) renders as Offline.
/// </remarks>
public static class PresenceStatusHelpers
{
    /// <summary>
    /// Maps a presence status string to the CSS class used to color the presence dot.
    /// </summary>
    /// <param name="status">The canonical presence status string, or <c>null</c>.</param>
    /// <returns>A <c>presence-*</c> CSS class; unrecognized values map to <c>presence-offline</c>.</returns>
    public static string GetCssClass(string? status) => status switch
    {
        "Online" => "presence-online",
        "Away" => "presence-away",
        "DoNotDisturb" => "presence-dnd",
        "Offline" => "presence-offline",
        _ => "presence-offline"
    };

    /// <summary>
    /// Maps a presence status string to its friendly display label.
    /// </summary>
    /// <param name="status">The canonical presence status string, or <c>null</c>.</param>
    /// <returns>A human-readable label; unrecognized values map to <c>Offline</c>.</returns>
    public static string GetLabel(string? status) => status switch
    {
        "Online" => "Online",
        "Away" => "Idle",
        "DoNotDisturb" => "Do Not Disturb",
        "Offline" => "Offline",
        _ => "Offline"
    };

    /// <summary>
    /// Converts a <see cref="PresenceState"/> to its canonical wire status string.
    /// </summary>
    /// <param name="state">The presence state.</param>
    /// <returns>The enum <see cref="PresenceState"/> name, e.g. <c>"DoNotDisturb"</c>.</returns>
    public static string ToStatusString(PresenceState state) => state.ToString();

    /// <summary>
    /// Formats the last-seen label shown beside a Direct Message peer in the sidebar.
    /// Online peers render as "Online"; other peers render a relative
    /// "Last seen …" label when a timestamp is known, or fall back to the presence label.
    /// </summary>
    /// <param name="status">The canonical presence status string, or <c>null</c>.</param>
    /// <param name="lastSeenLocal">The peer's last-seen timestamp in the viewer's local time, or <c>null</c>.</param>
    /// <param name="nowLocal">The current time in the viewer's local time.</param>
    /// <returns>The display text for the DM row.</returns>
    public static string FormatLastSeen(
        string? status,
        DateTime? lastSeenLocal,
        DateTime nowLocal)
    {
        if (status == "Online")
        {
            return "Online";
        }

        if (lastSeenLocal is not { } lastSeen)
        {
            return GetLabel(status);
        }

        var elapsed = nowLocal - lastSeen;
        if (elapsed < TimeSpan.FromMinutes(1))
        {
            return "Last seen just now";
        }

        if (elapsed < TimeSpan.FromHours(24))
        {
            var totalMinutes = (int)elapsed.TotalMinutes;
            var hours = totalMinutes / 60;
            var minutes = totalMinutes % 60;

            if (hours == 0)
            {
                return $"Last seen {minutes}m ago";
            }

            return minutes == 0
                ? $"Last seen {hours}h ago"
                : $"Last seen {hours}h {minutes}m ago";
        }

        return lastSeen.Year == nowLocal.Year
            ? $"Last seen {lastSeen.ToString("MMM d")}"
            : $"Last seen {lastSeen.ToString("MMM d, yyyy")}";
    }
}
