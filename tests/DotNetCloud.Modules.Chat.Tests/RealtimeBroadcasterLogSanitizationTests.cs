using DotNetCloud.Modules.Chat.Data.Services;
using DotNetCloud.Modules.Chat.Host.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCloud.Modules.Chat.Tests;

/// <summary>
/// Regression tests for the CodeQL <c>cs/log-forging</c> alerts in the Chat realtime broadcasters:
/// user-provided group/event/role names must be sanitized before they reach a log entry.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class RealtimeBroadcasterLogSanitizationTests
{
    private const string Crlf = "group\r\nforged line";

    private string? _originalEndpoint;
    private string? _originalModuleId;

    [TestInitialize]
    public void SaveEnvironment()
    {
        _originalEndpoint = Environment.GetEnvironmentVariable("DOTNETCLOUD_CORE_ENDPOINT");
        _originalModuleId = Environment.GetEnvironmentVariable("DOTNETCLOUD_MODULE_ID");
    }

    [TestCleanup]
    public void RestoreEnvironment()
    {
        Environment.SetEnvironmentVariable("DOTNETCLOUD_CORE_ENDPOINT", _originalEndpoint);
        Environment.SetEnvironmentVariable("DOTNETCLOUD_MODULE_ID", _originalModuleId);
    }

    [TestMethod]
    public async Task NullRealtimeBroadcaster_BroadcastAsync_CrlfInGroupOrEvent_DoesNotWriteLineBreaksToLog()
    {
        var logger = new TestLogger<NullRealtimeBroadcasterService>();
        var broadcaster = new NullRealtimeBroadcasterService(logger);

        await broadcaster.BroadcastAsync(Crlf, Crlf, new { });

        AssertNoLineBreaks(logger);
        Assert.IsTrue(
            logger.LogEntries.Any(e => e.Message.Contains("group forged line", StringComparison.Ordinal)),
            "the sanitized values should still be logged");
    }

    [TestMethod]
    public async Task NullRealtimeBroadcaster_SendToUserAsync_CrlfInEvent_DoesNotWriteLineBreaksToLog()
    {
        var logger = new TestLogger<NullRealtimeBroadcasterService>();
        var broadcaster = new NullRealtimeBroadcasterService(logger);

        await broadcaster.SendToUserAsync(Guid.CreateVersion7(), Crlf, new { });

        AssertNoLineBreaks(logger);
    }

    [TestMethod]
    public async Task NullRealtimeBroadcaster_SendToRoleAsync_CrlfInRoleOrEvent_DoesNotWriteLineBreaksToLog()
    {
        var logger = new TestLogger<NullRealtimeBroadcasterService>();
        var broadcaster = new NullRealtimeBroadcasterService(logger);

        await broadcaster.SendToRoleAsync(Crlf, Crlf, new { });

        AssertNoLineBreaks(logger);
    }

    [TestMethod]
    public async Task NullRealtimeBroadcaster_GroupMembership_CrlfInGroup_DoesNotWriteLineBreaksToLog()
    {
        var logger = new TestLogger<NullRealtimeBroadcasterService>();
        var broadcaster = new NullRealtimeBroadcasterService(logger);

        await broadcaster.AddToGroupAsync(Guid.CreateVersion7(), Crlf);
        await broadcaster.RemoveFromGroupAsync(Guid.CreateVersion7(), Crlf);

        AssertNoLineBreaks(logger);
    }

    [TestMethod]
    public async Task GrpcRealtimeBroadcaster_BroadcastAsync_CrlfInGroupOrEvent_DoesNotWriteLineBreaksToLog()
    {
        // A closed loopback port: the gRPC call fails fast and takes the catch path that logs.
        Environment.SetEnvironmentVariable("DOTNETCLOUD_CORE_ENDPOINT", "http://127.0.0.1:1");
        Environment.SetEnvironmentVariable("DOTNETCLOUD_MODULE_ID", "dotnetcloud.chat");
        var logger = new TestLogger<GrpcRealtimeBroadcaster>();

        using var broadcaster = new GrpcRealtimeBroadcaster(logger);
        await broadcaster.BroadcastAsync(Crlf, Crlf, new { });

        AssertNoLineBreaks(logger);
        Assert.IsTrue(
            logger.LogEntries.Any(e => e.Message.Contains("group forged line", StringComparison.Ordinal)),
            "the sanitized values should still be logged");
    }

    [TestMethod]
    public async Task GrpcRealtimeBroadcaster_SendToUserAsync_CrlfInEvent_DoesNotWriteLineBreaksToLog()
    {
        Environment.SetEnvironmentVariable("DOTNETCLOUD_CORE_ENDPOINT", "http://127.0.0.1:1");
        Environment.SetEnvironmentVariable("DOTNETCLOUD_MODULE_ID", "dotnetcloud.chat");
        var logger = new TestLogger<GrpcRealtimeBroadcaster>();

        using var broadcaster = new GrpcRealtimeBroadcaster(logger);
        await broadcaster.SendToUserAsync(Guid.CreateVersion7(), Crlf, new { });

        AssertNoLineBreaks(logger);
    }

    private static void AssertNoLineBreaks<T>(TestLogger<T> logger)
    {
        Assert.IsFalse(
            logger.LogEntries.Any(e => e.Message.Contains('\r') || e.Message.Contains('\n')),
            "log entries must not contain line breaks: " +
            string.Join(" | ", logger.LogEntries.Select(e => e.Message)));
    }
}
