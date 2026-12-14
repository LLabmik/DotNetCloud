namespace DotNetCloud.Core.Grpc;

/// <summary>
/// Names the environment variables the core uses to configure a module host process.
/// </summary>
public static class ModuleHostEnvironment
{
    /// <summary>
    /// The environment variable carrying the process id of the core that launched the module host.
    /// </summary>
    /// <remarks>
    /// The module host compares this value with its real parent process id after arming
    /// <c>PR_SET_PDEATHSIG</c>. Linux can reparent an orphaned child to a subreaper instead of
    /// PID 1, so checking against PID 1 alone can miss a dead core; comparing with the launching
    /// core's pid also closes the race between process creation and the <c>prctl</c> call.
    /// </remarks>
    public const string CoreProcessId = "DOTNETCLOUD_CORE_PROCESS_ID";
}
