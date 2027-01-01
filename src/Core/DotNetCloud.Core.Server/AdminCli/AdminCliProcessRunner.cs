using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DotNetCloud.Core.Server.AdminCli;

/// <summary>
/// Runs one <c>dotnetcloud</c> CLI child process with redirected streams and async I/O.
/// </summary>
/// <remarks>
/// Streams are read with <c>ReadAsync</c> so no thread blocks on the child; stdin stays open for
/// interactive prompts. Cancellation attempts a graceful stop first (SIGTERM on Unix,
/// <c>CloseMainWindow</c> on Windows) and escalates to killing the process tree.
/// </remarks>
public sealed class AdminCliProcessRunner : IAsyncDisposable
{
    private readonly object _gate = new();
    private Process? _process;
    private StreamWriter? _stdin;
    private bool _disposed;
    private bool _cancelRequested;

    /// <summary>Raised for each chunk of child output: (stream name, text).</summary>
    public event Action<string, string>? OutputReceived;

    /// <summary>Raised when the child process has exited.</summary>
    public event Action<int>? Exited;

    /// <summary>Starts the process and streams output until exit; returns the exit code.</summary>
    public async Task<int> RunAsync(ProcessStartInfo startInfo)
    {
        ArgumentNullException.ThrowIfNull(startInfo);

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        lock (_gate)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(AdminCliProcessRunner));
            }
        }

        if (!process.Start())
        {
            throw new InvalidOperationException("Failed to start the dotnetcloud CLI process.");
        }

        bool alreadyCancelled;
        lock (_gate)
        {
            _process = process;
            alreadyCancelled = _cancelRequested;
        }

        _stdin = process.StandardInput;
        _stdin.AutoFlush = false;
        _stdin.NewLine = "\n";

        using var readCts = new CancellationTokenSource();

        var stdoutTask = PumpAsync(process.StandardOutput, "stdout", readCts.Token);
        var stderrTask = PumpAsync(process.StandardError, "stderr", readCts.Token);

        if (alreadyCancelled)
        {
            // Cancel arrived before the process had started — stop it as soon as it is up.
            _ = Task.Run(() => CancelProcessAsync(process, CancellationToken.None));
        }

        await process.WaitForExitAsync().ConfigureAwait(false);

        // Give the read loops a moment to drain the final buffered output, then stop them.
        var drain = Task.WhenAll(stdoutTask, stderrTask);
        await Task.WhenAny(drain, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false);
        readCts.Cancel();

        var exitCode = process.ExitCode;
        Exited?.Invoke(exitCode);
        return exitCode;
    }

    /// <summary>Writes a line of input to the child process stdin.</summary>
    public async Task<bool> WriteInputAsync(string text, CancellationToken cancellationToken = default)
    {
        var stdin = _stdin;
        if (stdin is null)
        {
            return false;
        }

        try
        {
            await stdin.WriteLineAsync(text.AsMemory(), cancellationToken).ConfigureAwait(false);
            await stdin.FlushAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// Requests a graceful stop, waits briefly, then kills the process tree.
    /// </summary>
    public async Task CancelAsync(CancellationToken cancellationToken = default)
    {
        Process? process;
        lock (_gate)
        {
            _cancelRequested = true;
            process = _process;
        }

        if (process is null)
        {
            // Process has not started yet; RunAsync will cancel it right after Start().
            return;
        }

        await CancelProcessAsync(process, cancellationToken).ConfigureAwait(false);
    }

    private static async Task CancelProcessAsync(Process process, CancellationToken cancellationToken)
    {
        try
        {
            if (process.HasExited)
            {
                return;
            }

            if (OperatingSystem.IsWindows())
            {
                if (!process.CloseMainWindow())
                {
                    process.Kill(entireProcessTree: true);
                    return;
                }
            }
            else
            {
                TrySendSigTerm(process.Id);
            }
        }
        catch
        {
            // Process may have already exited.
            return;
        }

        try
        {
            using var grace = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            grace.CancelAfter(TimeSpan.FromSeconds(2));
            await process.WaitForExitAsync(grace.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            KillProcessTree(process);
        }
        catch
        {
            KillProcessTree(process);
        }
    }

    /// <summary>Immediately kills the process tree (used on shutdown / hard expiry).</summary>
    public void KillProcessTree()
    {
        Process? process;
        lock (_gate)
        {
            process = _process;
        }

        if (process is not null)
        {
            KillProcessTree(process);
        }
    }

    private static void KillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Already exited.
        }
    }

    private async Task PumpAsync(StreamReader reader, string stream, CancellationToken cancellationToken)
    {
        var buffer = new char[1024];
        try
        {
            while (true)
            {
                var read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                var chunk = new string(buffer, 0, read);
                if (chunk.Length > 0)
                {
                    OutputReceived?.Invoke(stream, chunk);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Process exited or stream stopped.
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Pipe closed.
        }
    }

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int NativeKill(int pid, int sig);

    private static void TrySendSigTerm(int pid)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            NativeKill(pid, 15); // SIGTERM
        }
        catch
        {
            // Best effort; caller escalates to Kill(entireProcessTree: true).
        }
    }

    /// <summary>Synchronously releases resources and kills any running process tree.</summary>
    public void DisposeProcess()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        try
        {
            _stdin?.Dispose();
        }
        catch
        {
            // Ignore.
        }

        KillProcessTree();
        _process?.Dispose();
        _process = null;
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        DisposeProcess();
        return ValueTask.CompletedTask;
    }
}
