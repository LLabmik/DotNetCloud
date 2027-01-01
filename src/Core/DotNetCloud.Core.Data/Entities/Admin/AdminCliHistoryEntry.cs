namespace DotNetCloud.Core.Data.Entities.Admin;

/// <summary>
/// One entry in an administrator's Admin CLI command history.
/// </summary>
/// <remarks>
/// The command line recorded here is the validated, normalized command only — interactive
/// input (prompts, choices, passwords) is never stored. Rows are cascade-deleted with the
/// owning administrator.
/// </remarks>
public sealed class AdminCliHistoryEntry
{
    /// <summary>Unique identifier for this history entry.</summary>
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>The administrator who ran the command.</summary>
    public Guid UserId { get; set; }

    /// <summary>Validated command line (e.g. <c>module list</c>).</summary>
    public string CommandLine { get; set; } = string.Empty;

    /// <summary>Risk classification of the command: ReadOnly, Mutating or Destructive.</summary>
    public string Risk { get; set; } = string.Empty;

    /// <summary>Lifecycle status: Running, Completed, Failed, Cancelled or Interrupted.</summary>
    public string Status { get; set; } = "Running";

    /// <summary>When the command was started (UTC).</summary>
    public DateTime StartedAtUtc { get; set; } = DateTime.UtcNow;

    /// <summary>When the command finished (UTC), or <see langword="null"/> while it is running.</summary>
    public DateTime? FinishedAtUtc { get; set; }

    /// <summary>Process exit code, or <see langword="null"/> when the command did not exit normally.</summary>
    public int? ExitCode { get; set; }

    /// <summary>Wall-clock duration in milliseconds, or <see langword="null"/> while it is running.</summary>
    public long? DurationMs { get; set; }
}
