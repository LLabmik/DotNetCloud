using System.Collections.Concurrent;

namespace DotNetCloud.Core.Server.Supervisor;

/// <summary>
/// One line of module output, as the supervisor read it.
/// </summary>
/// <param name="At">When the line arrived.</param>
/// <param name="IsError">Whether it came from stderr.</param>
/// <param name="Text">The line.</param>
public sealed record ModuleOutputLine(DateTimeOffset At, bool IsError, string Text);

/// <summary>
/// Keeps the most recent output lines of each module process.
/// </summary>
/// <remarks>
/// <para>
/// Module stdout and stderr go to the server's log sink, which a developer running
/// <c>dotnetcloud module dev</c> has no channel to — so a failed deploy could only say "the server log
/// has its output". The supervisor already reads every line to log it; keeping the last few hundred
/// costs a bounded amount of memory and lets a development endpoint hand them back.
/// </para>
/// <para>
/// Deliberately not part of <c>/health/ready</c>: that endpoint is polled twice a second and its
/// answers are cached, and a log tail would bloat both.
/// </para>
/// </remarks>
public sealed class ModuleOutputTail
{
    /// <summary>How many lines are kept per module.</summary>
    public const int LinesPerModule = 200;

    /// <summary>Longer lines are truncated so one runaway log line cannot occupy the whole ring.</summary>
    private const int MaxLineLength = 2000;

    private readonly ConcurrentDictionary<string, ConcurrentQueue<ModuleOutputLine>> _byModule =
        new(StringComparer.Ordinal);

    /// <summary>
    /// Records one line of a module's output.
    /// </summary>
    /// <param name="moduleId">The module.</param>
    /// <param name="line">The line, without its terminator.</param>
    /// <param name="isError">Whether it came from stderr.</param>
    public void Add(string moduleId, string line, bool isError)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        ArgumentNullException.ThrowIfNull(line);

        var queue = _byModule.GetOrAdd(moduleId, _ => new ConcurrentQueue<ModuleOutputLine>());
        var text = line.Length > MaxLineLength ? line[..MaxLineLength] + "..." : line;
        queue.Enqueue(new ModuleOutputLine(DateTimeOffset.UtcNow, isError, text));

        while (queue.Count > LinesPerModule && queue.TryDequeue(out _))
        {
            // Drop the oldest line; the ring is bounded by design.
        }
    }

    /// <summary>
    /// Reads what is currently buffered for a module, oldest first.
    /// </summary>
    /// <param name="moduleId">The module.</param>
    /// <returns>The buffered lines; empty when the module has written nothing this run.</returns>
    public IReadOnlyList<ModuleOutputLine> Read(string moduleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        return _byModule.TryGetValue(moduleId, out var queue) ? queue.ToArray() : [];
    }

    /// <summary>
    /// Forgets a module's buffered output, so a new process starts with an empty tail.
    /// </summary>
    /// <param name="moduleId">The module.</param>
    public void Clear(string moduleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        _byModule.TryRemove(moduleId, out _);
    }
}
