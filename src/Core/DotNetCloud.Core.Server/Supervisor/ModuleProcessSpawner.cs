using System.Collections.Concurrent;
using System.Diagnostics;

namespace DotNetCloud.Core.Server.Supervisor;

/// <summary>
/// Starts module host processes from one dedicated, long-lived thread.
/// </summary>
/// <remarks>
/// <para>
/// On Linux, <c>PR_SET_PDEATHSIG</c> is tied to the thread that created the child process, not the
/// parent process. When a thread-pool thread calls <see cref="Process.Start(ProcessStartInfo)"/>,
/// its eventual retirement makes the kernel deliver the configured signal to every child it
/// launched even though the core process is still running.
/// </para>
/// <para>
/// Pumping all starts from a single thread that lives for the core process's lifetime aligns the
/// parent-death signal with the core's actual lifetime.
/// </para>
/// </remarks>
internal static class ModuleProcessSpawner
{
    private static readonly BlockingCollection<Action> PendingStarts = new();

    static ModuleProcessSpawner()
    {
        var spawner = new Thread(Pump)
        {
            IsBackground = true,
            Name = "DotNetCloud.ModuleSpawner",
        };
        spawner.Start();
    }

    /// <summary>
    /// Starts a process on the dedicated module-spawner thread.
    /// </summary>
    /// <param name="startInfo">The process start information.</param>
    /// <returns>The started process.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="startInfo"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The platform returned no process handle.
    /// </exception>
    public static Process Start(ProcessStartInfo startInfo)
    {
        ArgumentNullException.ThrowIfNull(startInfo);

        var completion = new TaskCompletionSource<Process>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        PendingStarts.Add(() =>
        {
            try
            {
                var process = Process.Start(startInfo);
                if (process is null)
                {
                    completion.TrySetException(new InvalidOperationException(
                        "Process.Start returned null for the module host."));
                }
                else
                {
                    completion.TrySetResult(process);
                }
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        });

        return completion.Task.GetAwaiter().GetResult();
    }

    private static void Pump()
    {
        foreach (var action in PendingStarts.GetConsumingEnumerable())
        {
            action();
        }
    }
}
