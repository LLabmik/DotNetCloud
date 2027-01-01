// Licensed under the Apache License, Version 2.0.

namespace DotNetCloud.Client.Core.Sync;

/// <summary>
/// Normalises server timestamps. Server models deserialize <c>DateTime</c> values whose
/// <see cref="DateTimeKind"/> may be <see cref="DateTimeKind.Unspecified"/>; comparing them to
/// <c>File.GetLastWriteTimeUtc</c> (which is always UTC) without normalising shifts the value by
/// the machine's time-zone offset and makes every placeholder look locally modified.
/// </summary>
internal static class SyncTime
{
    /// <summary>
    /// Returns <paramref name="value"/> as UTC. Unspecified values are treated as UTC (the server
    /// stores and sends UTC); <c>default</c> falls back to the current time.
    /// </summary>
    public static DateTime ToUtc(DateTime value) => value == default
        ? DateTime.UtcNow
        : value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };
}
