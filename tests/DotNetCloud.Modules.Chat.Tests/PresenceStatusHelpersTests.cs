using DotNetCloud.Core.DTOs;
using DotNetCloud.Modules.Chat.UI;

namespace DotNetCloud.Modules.Chat.Tests;

/// <summary>
/// Tests for the shared 4-state presence display helpers used across chat UI presence
/// indicators (DM sidebar dots, DM thread header, member list rows).
/// </summary>
[TestClass]
public class PresenceStatusHelpersTests
{
    [TestMethod]
    [DataRow("Online", "presence-online")]
    [DataRow("Away", "presence-away")]
    [DataRow("DoNotDisturb", "presence-dnd")]
    [DataRow("Offline", "presence-offline")]
    [DataRow(null, "presence-offline")]
    [DataRow("", "presence-offline")]
    [DataRow("  ", "presence-offline")]
    [DataRow("unknown", "presence-offline")]
    public void GetCssClass_MapsEachState(string? status, string expected)
    {
        Assert.AreEqual(expected, PresenceStatusHelpers.GetCssClass(status));
    }

    [TestMethod]
    [DataRow("Online", "Online")]
    [DataRow("Away", "Idle")]
    [DataRow("DoNotDisturb", "Do Not Disturb")]
    [DataRow("Offline", "Offline")]
    [DataRow(null, "Offline")]
    [DataRow("", "Offline")]
    public void GetLabel_MapsEachStateToFriendlyText(string? status, string expected)
    {
        Assert.AreEqual(expected, PresenceStatusHelpers.GetLabel(status));
    }

    [TestMethod]
    [DataRow(PresenceState.Online, "Online")]
    [DataRow(PresenceState.Away, "Away")]
    [DataRow(PresenceState.DoNotDisturb, "DoNotDisturb")]
    [DataRow(PresenceState.Offline, "Offline")]
    public void ToStatusString_MatchesCanonicalNames(PresenceState state, string expected)
    {
        Assert.AreEqual(expected, PresenceStatusHelpers.ToStatusString(state));
    }

    [TestMethod]
    public void ToStatusString_DoesNotEmitJsonNumbers()
    {
        // The canonical wire representation is the enum NAME (DoNotDisturb), which both the
        // Blazor in-process UI and the SignalR/JSON wire format depend on.
        Assert.AreEqual("DoNotDisturb", PresenceStatusHelpers.ToStatusString(PresenceState.DoNotDisturb));
        Assert.AreNotEqual("3", PresenceStatusHelpers.ToStatusString(PresenceState.DoNotDisturb));
    }

    private static readonly DateTime Now = new(2026, 12, 16, 15, 0, 0);

    [TestMethod]
    public void FormatLastSeen_Online_ReturnsOnline()
    {
        var result = PresenceStatusHelpers.FormatLastSeen("Online", Now.AddMinutes(-5), Now);

        Assert.AreEqual("Online", result);
    }

    [TestMethod]
    [DataRow("Offline", "Offline")]
    [DataRow("Away", "Idle")]
    [DataRow("DoNotDisturb", "Do Not Disturb")]
    public void FormatLastSeen_NoLastSeenTimestamp_FallsBackToPresenceLabel(string status, string expected)
    {
        var result = PresenceStatusHelpers.FormatLastSeen(status, null, Now);

        Assert.AreEqual(expected, result);
    }

    [TestMethod]
    [DataRow(30, "Last seen just now")]
    [DataRow(60, "Last seen 1m ago")]
    [DataRow(300, "Last seen 5m ago")]
    [DataRow(7200, "Last seen 2h ago")]
    [DataRow(7500, "Last seen 2h 5m ago")]
    [DataRow(82800, "Last seen 23h ago")]
    public void FormatLastSeen_RecentTimestamp_ReturnsRelativeLabel(int secondsAgo, string expected)
    {
        var result = PresenceStatusHelpers.FormatLastSeen("Offline", Now.AddSeconds(-secondsAgo), Now);

        Assert.AreEqual(expected, result);
    }

    [TestMethod]
    public void FormatLastSeen_FutureTimestamp_TreatedAsJustNow()
    {
        var result = PresenceStatusHelpers.FormatLastSeen("Offline", Now.AddMinutes(2), Now);

        Assert.AreEqual("Last seen just now", result);
    }

    [TestMethod]
    public void FormatLastSeen_MoreThanADay_ReturnsLastDateSeen()
    {
        var lastSeen = Now.AddDays(-1).AddHours(-5); // yesterday 10:00

        var result = PresenceStatusHelpers.FormatLastSeen("Offline", lastSeen, Now);

        Assert.AreEqual($"Last seen {lastSeen.ToString("MMM d")}", result);
    }

    [TestMethod]
    public void FormatLastSeen_OlderSameYear_ReturnsShortDate()
    {
        var lastSeen = new DateTime(2026, 12, 1, 10, 0, 0);

        var result = PresenceStatusHelpers.FormatLastSeen("Offline", lastSeen, Now);

        Assert.AreEqual($"Last seen {lastSeen.ToString("MMM d")}", result);
    }

    [TestMethod]
    public void FormatLastSeen_OlderDifferentYear_IncludesYear()
    {
        var lastSeen = new DateTime(2025, 12, 1, 10, 0, 0);

        var result = PresenceStatusHelpers.FormatLastSeen("Offline", lastSeen, Now);

        Assert.AreEqual($"Last seen {lastSeen.ToString("MMM d, yyyy")}", result);
    }
}
