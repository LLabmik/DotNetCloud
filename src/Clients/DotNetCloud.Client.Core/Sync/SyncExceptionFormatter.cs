namespace DotNetCloud.Client.Core.Sync;

using Microsoft.Data.Sqlite;

/// <summary>
/// Formats exceptions for display in the SyncTray UI.
/// </summary>
/// <remarks>
/// EF Core wraps every failed <c>SaveChanges</c> in a <c>DbUpdateException</c> whose message is
/// the generic "An error occurred while saving the entity changes. See the inner exception for
/// details." — the actual cause (for example "UNIQUE constraint failed: FileRecords.LocalPath"
/// or "database is locked") lives in the inner exception. Surfacing only the outer message makes
/// a client-side state-database failure indistinguishable from any other error, so the inner
/// chain is folded into the displayed message. The full exception (with stack trace) is still
/// written to the log by the caller.
/// </remarks>
internal static class SyncExceptionFormatter
{
    private const int MaxLength = 400;

    /// <summary>SQLite error code for a write against a read-only database file or folder.</summary>
    private const int SqliteErrorReadOnly = 8;

    /// <summary>
    /// Describes a sync-pass failure. A SQLite "attempt to write a readonly database" (error 8)
    /// is rewritten into an actionable message naming the state database, because the raw text
    /// gives the user nothing to act on.
    /// </summary>
    /// <param name="ex">The exception that failed the sync pass.</param>
    /// <param name="stateDatabasePath">Path of the context's local state database, when known.</param>
    /// <returns>A user-facing error description.</returns>
    public static string DescribeSyncFailure(Exception ex, string? stateDatabasePath = null)
    {
        if (!string.IsNullOrWhiteSpace(stateDatabasePath) && ContainsSqliteError(ex, SqliteErrorReadOnly))
        {
            return OperatingSystem.IsWindows()
                ? $"The local sync state database '{stateDatabasePath}' is not writable. Clear the " +
                  "Read-only attribute on the file and its folder, or repair the folder permissions " +
                  "(elevated PowerShell: icacls \"<sync data folder>\" /grant \"Users:(OI)(CI)F\" /T) " +
                  "if it was created by an elevated run, then restart SyncTray."
                : $"The local sync state database '{stateDatabasePath}' is not writable. Ensure the " +
                  "current user owns the sync data directory and has write permission on it, then " +
                  "restart SyncTray.";
        }

        return Describe(ex);
    }

    private static bool ContainsSqliteError(Exception ex, int sqliteErrorCode)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is SqliteException sqlite && sqlite.SqliteErrorCode == sqliteErrorCode)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Builds a single-line, length-bounded description of <paramref name="ex"/> that includes
    /// the inner-exception chain.
    /// </summary>
    /// <param name="ex">The exception to describe.</param>
    /// <returns>A display string such as <c>"outer message → inner message"</c>.</returns>
    public static string Describe(Exception ex)
    {
        var parts = new List<string>();
        for (var current = ex; current is not null; current = current.InnerException)
        {
            var message = current.Message?.Trim();
            if (string.IsNullOrWhiteSpace(message))
                continue;

            // Only the first line is useful in the UI; stack-trace style detail stays in the log.
            var firstLine = message.Split('\n')[0].Trim();
            if (firstLine.Length == 0 || parts.Contains(firstLine, StringComparer.Ordinal))
                continue;

            parts.Add(firstLine);
        }

        if (parts.Count == 0)
            return ex.GetType().Name;

        var combined = string.Join(" → ", parts);
        return combined.Length > MaxLength ? combined[..MaxLength] + "…" : combined;
    }
}
