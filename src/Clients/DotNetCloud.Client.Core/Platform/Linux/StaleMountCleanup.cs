// Licensed under the Apache License, Version 2.0.

using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Client.Core.Platform.Linux;

/// <summary>
/// Detects and detaches FUSE mounts left behind by a crashed or killed daemon.
/// </summary>
/// <remarks>
/// A stale mount makes the sync root unusable: <c>Directory.CreateDirectory</c> fails with
/// "already exists", every access blocks in <c>request_wait_answer</c>, and the sync engine
/// cannot start. Running this before engines start recovers automatically after a crash.
/// This is a no-op on platforms without FUSE.
/// </remarks>
public static class StaleMountCleanup
{
    /// <summary>
    /// Detaches a FUSE mount at <paramref name="mountPoint"/> when one is present.
    /// </summary>
    /// <returns><see langword="true"/> when a stale mount was detached.</returns>
    public static bool TryDetach(string mountPoint, ILogger logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mountPoint);
        ArgumentNullException.ThrowIfNull(logger);

        if (!OperatingSystem.IsLinux())
            return false;

        try
        {
            if (GetFuseConnectionId(mountPoint) is not { } connectionId)
                return false;

            logger.LogWarning(
                "Detected a stale FUSE mount at {SyncRoot} (connection {ConnectionId}); detaching it.",
                mountPoint, connectionId);

            RunFusermount("-uz", mountPoint);

            if (GetFuseConnectionId(mountPoint) is not { } remaining)
                return true;

            // Connection ids are kernel-assigned decimal numbers; anything else is not ours.
            if (!remaining.All(char.IsAsciiDigit))
                return false;

            var abortPath = $"/sys/fs/fuse/connections/{remaining}/abort";
            if (File.Exists(abortPath))
            {
                File.WriteAllText(abortPath, "1");
                logger.LogWarning("Aborted stale FUSE connection {ConnectionId}.", remaining);
            }

            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not detect or detach a stale FUSE mount at {SyncRoot}.", mountPoint);
            return false;
        }
    }

    /// <summary>
    /// Returns the FUSE connection id (minor device number) for <paramref name="mountPoint"/>,
    /// or <see langword="null"/> when the path is not a FUSE mount.
    /// </summary>
    private static string? GetFuseConnectionId(string mountPoint)
    {
        const string mountInfoPath = "/proc/self/mountinfo";
        if (!File.Exists(mountInfoPath))
            return null;

        var expected = Path.GetFullPath(mountPoint);

        foreach (var line in File.ReadLines(mountInfoPath))
        {
            var parts = line.Split(' ');
            if (parts.Length < 5)
                continue;

            // Mountinfo escapes spaces as \040.
            if (!string.Equals(parts[4].Replace("\\040", " ", StringComparison.Ordinal), expected, StringComparison.Ordinal))
                continue;

            // Field 3 is "major:minor"; the FUSE connection id is the minor.
            var device = parts[2];
            var colon = device.IndexOf(':');
            return colon >= 0 ? device[(colon + 1)..] : null;
        }

        return null;
    }

    private static void RunFusermount(string option, string mountPoint)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "fusermount3",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add(option);
        startInfo.ArgumentList.Add(mountPoint);

        using var proc = new Process { StartInfo = startInfo };
        proc.Start();
        proc.WaitForExit(5000);
    }
}
