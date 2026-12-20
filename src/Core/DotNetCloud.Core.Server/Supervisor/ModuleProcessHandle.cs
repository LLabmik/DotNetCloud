using System.Diagnostics;
using DotNetCloud.Core.Modules.Supervisor;

namespace DotNetCloud.Core.Server.Supervisor;

/// <summary>
/// Represents a running module process with its handle, metadata, and health status.
/// </summary>
internal sealed class ModuleProcessHandle : IDisposable
{
    private readonly object _lock = new();
    private Process? _process;
    private bool _disposed;

    public required string ModuleId { get; init; }
    public required string ModuleName { get; init; }
    public required string Version { get; init; }
    public required string ExecutablePath { get; init; }
    public required string GrpcEndpoint { get; init; }
    public required RestartPolicy RestartPolicy { get; init; }
    public int MaxRestartAttempts { get; init; } = 5;

    public ModuleProcessStatus Status { get; private set; } = ModuleProcessStatus.Stopped;
    public DateTime? StartedAt { get; private set; }
    public DateTime? LastHealthCheckAt { get; private set; }
    public int ConsecutiveRestarts { get; private set; }
    public long TotalRestarts { get; private set; }
    public string? LastError { get; private set; }

    /// <summary>
    /// Number of consecutive failed health probes. Drives
    /// <see cref="ProcessSupervisorOptions.UnhealthyThreshold"/>: reaching it restarts the module
    /// instead of leaving it stuck in <see cref="ModuleProcessStatus.Degraded"/> forever.
    /// A module that answers <c>Degraded</c> is alive and does not increment this counter.
    /// </summary>
    public int ConsecutiveHealthFailures { get; private set; }

    public int? ProcessId
    {
        get
        {
            lock (_lock)
            {
                try
                {
                    return _process?.HasExited == false ? _process.Id : null;
                }
                catch
                {
                    return null;
                }
            }
        }
    }

    public long? MemoryUsageBytes
    {
        get
        {
            lock (_lock)
            {
                try
                {
                    return _process?.HasExited == false ? _process.WorkingSet64 : null;
                }
                catch
                {
                    return null;
                }
            }
        }
    }

    /// <summary>
    /// Total processor time consumed by the module process, or <c>null</c> when the
    /// process has exited or the value cannot be read.
    /// </summary>
    public TimeSpan? TotalProcessorTime
    {
        get
        {
            lock (_lock)
            {
                try
                {
                    return _process?.HasExited == false ? _process.TotalProcessorTime : null;
                }
                catch
                {
                    return null;
                }
            }
        }
    }

    public bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                try
                {
                    return _process is not null && !_process.HasExited;
                }
                catch
                {
                    return false;
                }
            }
        }
    }

    public void SetProcess(Process process)
    {
        lock (_lock)
        {
            _process?.Dispose();
            _process = process;
            Status = ModuleProcessStatus.Running;
            StartedAt = DateTime.UtcNow;
        }
    }

    public void SetStatus(ModuleProcessStatus status, string? error = null)
    {
        lock (_lock)
        {
            Status = status;
            if (error is not null)
            {
                LastError = error;
            }

            if (status == ModuleProcessStatus.Stopped)
            {
                StartedAt = null;
            }
        }
    }

    public void RecordHealthCheck()
    {
        lock (_lock)
        {
            LastHealthCheckAt = DateTime.UtcNow;
            ConsecutiveHealthFailures = 0;

            if (Status == ModuleProcessStatus.Degraded)
            {
                Status = ModuleProcessStatus.Running;
            }
        }
    }

    /// <summary>
    /// Records a probe that reached the module but the module reported <c>Degraded</c>, for
    /// example because an optional dependency such as Ollama is unreachable.
    /// </summary>
    /// <remarks>
    /// The process is alive and serving; this is not a failed probe and must not count towards
    /// <see cref="ProcessSupervisorOptions.UnhealthyThreshold"/>. Consecutive failures are cleared
    /// and the status is kept <see cref="ModuleProcessStatus.Degraded"/> until a later Healthy
    /// probe restores <see cref="ModuleProcessStatus.Running"/>.
    /// </remarks>
    /// <param name="reason">Optional reason recorded on the handle.</param>
    public void RecordDegradedCheck(string? reason = null)
    {
        lock (_lock)
        {
            LastHealthCheckAt = DateTime.UtcNow;
            ConsecutiveHealthFailures = 0;
            Status = ModuleProcessStatus.Degraded;

            if (reason is not null)
            {
                LastError = reason;
            }
        }
    }

    /// <summary>
    /// Records a failed probe and returns the new consecutive-failure count.
    /// </summary>
    /// <returns>The number of consecutive failures, including this one.</returns>
    public int RecordHealthFailure()
    {
        lock (_lock)
        {
            return ++ConsecutiveHealthFailures;
        }
    }

    public void IncrementRestartCount()
    {
        lock (_lock)
        {
            ConsecutiveRestarts++;
            TotalRestarts++;
        }
    }

    /// <summary>
    /// Records a restart attempt using the count held outside the handle, so the value survives
    /// the handle being replaced on the next start.
    /// </summary>
    /// <param name="consecutiveRestarts">The persistent consecutive-attempt count.</param>
    public void RecordRestartAttempt(int consecutiveRestarts)
    {
        lock (_lock)
        {
            ConsecutiveRestarts = consecutiveRestarts;
            TotalRestarts++;
        }
    }

    /// <summary>
    /// Seeds the diagnostic counters from the persistent attempt count of a previous handle.
    /// </summary>
    /// <param name="consecutiveRestarts">The persistent consecutive-attempt count.</param>
    public void SeedRestartCount(int consecutiveRestarts)
    {
        lock (_lock)
        {
            ConsecutiveRestarts = consecutiveRestarts;
        }
    }

    /// <summary>
    /// Clears the consecutive failed health probes without changing the process status.
    /// </summary>
    public void ResetHealthFailures()
    {
        lock (_lock)
        {
            ConsecutiveHealthFailures = 0;
        }
    }

    public void ResetRestartCount()
    {
        lock (_lock)
        {
            ConsecutiveRestarts = 0;
        }
    }

    public ModuleProcessInfo ToProcessInfo()
    {
        lock (_lock)
        {
            return new ModuleProcessInfo
            {
                ModuleId = ModuleId,
                ModuleName = ModuleName,
                Version = Version,
                Status = Status,
                ProcessId = ProcessId,
                GrpcEndpoint = GrpcEndpoint,
                RestartPolicy = RestartPolicy,
                StartedAt = StartedAt,
                LastHealthCheckAt = LastHealthCheckAt,
                ConsecutiveRestarts = ConsecutiveRestarts,
                ConsecutiveHealthFailures = ConsecutiveHealthFailures,
                MaxRestartAttempts = MaxRestartAttempts,
                TotalRestarts = TotalRestarts,
                MemoryUsageBytes = MemoryUsageBytes,
                CpuTime = TotalProcessorTime,
                LastError = LastError
            };
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        lock (_lock)
        {
            try
            {
                _process?.Kill(entireProcessTree: true);
            }
            catch
            {
                // Ignore
            }

            _process?.Dispose();
            _process = null;
            _disposed = true;
        }
    }
}
