using System.Globalization;
using System.Runtime.InteropServices;
using DotNetCloud.Core.Modules.Supervisor;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;

namespace DotNetCloud.Core.Grpc;

/// <summary>
/// Binds a module host to the endpoint the process supervisor assigned.
/// </summary>
/// <remarks>
/// <para>
/// Every module host used to inline the same eight lines:
/// <c>new Uri(endpoint.Replace("unix://", "http://").Replace("net.pipe://", "http://"))</c> and then
/// bind <c>uri.Port</c> on loopback. For a socket endpoint that replacement yields a host-less URI
/// whose port is 80, so the socket path was silently discarded and every host would have raced for
/// <c>127.0.0.1:80</c>. This helper parses through <see cref="ModuleEndpoint"/> and binds the real
/// transport: <c>ListenUnixSocket</c>, <c>ListenNamedPipe</c>, or loopback TCP.
/// </para>
/// <para>
/// HTTP/2 cleartext (h2c) is used on every transport. <c>ModulePeerAuthenticationInterceptor</c>
/// stays registered in each host unchanged — it is transport-agnostic and fails closed when the host
/// was not launched by the supervisor.
/// </para>
/// </remarks>
public static class ModuleGrpcEndpointBinding
{
    /// <summary>The environment variable carrying the module's own gRPC endpoint.</summary>
    public const string GrpcEndpointVariable = "DOTNETCLOUD_GRPC_ENDPOINT";

    /// <summary>
    /// Configures Kestrel on <paramref name="builder"/> to listen on
    /// <see cref="GrpcEndpointVariable"/>.
    /// </summary>
    /// <param name="builder">The web application builder.</param>
    /// <returns>The endpoint that was bound, or <see langword="null"/> when the variable is unset.</returns>
    /// <remarks>
    /// An unset variable means the host was started outside the supervisor (a developer running it
    /// directly); it then keeps the default Kestrel URLs so it is still reachable for debugging.
    /// </remarks>
    public static ModuleEndpoint? ConfigureModuleGrpcEndpoint(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // A host that stops without a supervisor Stop request logs the same shutting-down banner as a
        // requested restart and exits 0, which leaves the supervisor unable to say why it died. This
        // records the initiator's stack whenever that happens; supervisor stops are marked first.
        builder.Services.AddSingleton<ModuleShutdownDiagnostics>();
        builder.Services.AddHostedService<ModuleShutdownTraceHostedService>();

        // The supervisor passes the per-module credential on stdin; read it before any caller can
        // build outbound metadata. A developer run has no stdin and keeps the environment fallback.
        ModuleIdentityMetadata.ReadTokenFromStandardInputIfNeeded();

        var raw = Environment.GetEnvironmentVariable(GrpcEndpointVariable);
        if (string.IsNullOrWhiteSpace(raw))
        {
            // Not launched by the supervisor (developer run, or an in-process test host such as
            // WebApplicationFactory). Do NOT arm the parent-death signal here: PR_SET_PDEATHSIG is
            // process-wide and fires when the thread that created this process exits, so in a test
            // host it would SIGTERM the shared test runner mid-run.
            return null;
        }

        // On Linux a host has no parent-death watch by default. If the core is SIGKILLed or OOM-killed,
        // the module kept running, the next core unlinked its socket and spawned a second host for the
        // same schema. Ask the kernel to terminate this process when its parent dies. Only the
        // supervisor launches hosts from a long-lived thread (the kernel tracks that thread, not the
        // module), so arm the watch for supervisor-launched hosts only.
        ParentProcessWatch.EnsureDiesWithParent();

        if (!ModuleEndpoint.TryParse(raw, out var endpoint))
        {
            Console.Error.WriteLine(
                $"ModuleGrpcEndpointBinding: '{raw}' is not a recognised endpoint; falling back to the default Kestrel URLs.");
            return null;
        }

        builder.WebHost.ConfigureKestrel(kestrel => Bind(kestrel, endpoint));
        return endpoint;
    }

    /// <summary>
    /// Terminates a module host when the core process that launched it dies. Linux only; Windows
    /// already relies on the supervisor's job object (KILL_ON_JOB_CLOSE).
    /// </summary>
    private static class ParentProcessWatch
    {
        private const int PrSetPdeathsig = 1;
        private const int SigTerm = 15;

        [DllImport("libc", SetLastError = true)]
        private static extern int prctl(int option, ulong arg2, ulong arg3, ulong arg4, ulong arg5);

        [DllImport("libc")]
        private static extern int getppid();

        public static void EnsureDiesWithParent()
        {
            if (!OperatingSystem.IsLinux())
            {
                return;
            }

            try
            {
                // Arm prctl first so a parent dying after this point still delivers the signal,
                // then check whether the parent already exited before the call.
                _ = prctl(PrSetPdeathsig, SigTerm, 0, 0, 0);

                var parentProcessId = getppid();
                var expectedParent = Environment.GetEnvironmentVariable(
                    ModuleHostEnvironment.CoreProcessId);
                var parentIsUnexpected = int.TryParse(
                    expectedParent,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var expectedParentId)
                    && parentProcessId != expectedParentId;

                // Reparenting to a subreaper does not always produce PID 1, so use the launching
                // core's pid when it was supplied.
                if (parentProcessId == 1 || parentIsUnexpected)
                {
                    Environment.Exit(1);
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                // A libc without prctl: keep the old behaviour rather than refusing to start.
            }
        }
    }

    /// <summary>
    /// Binds a Kestrel server to a parsed module endpoint over HTTP/2.
    /// </summary>
    /// <param name="kestrel">The Kestrel options.</param>
    /// <param name="endpoint">The module endpoint.</param>
    public static void Bind(KestrelServerOptions kestrel, ModuleEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(kestrel);
        ArgumentNullException.ThrowIfNull(endpoint);

        switch (endpoint.Transport)
        {
            case ModuleTransportKind.UnixDomainSocket:
                kestrel.ListenUnixSocket(endpoint.Address, listen => listen.Protocols = HttpProtocols.Http2);
                break;

            case ModuleTransportKind.NamedPipe:
                kestrel.ListenNamedPipe(endpoint.Address, listen => listen.Protocols = HttpProtocols.Http2);
                break;

            default:
                var port = new Uri(endpoint.ToEndpointString()).Port;
                kestrel.Listen(System.Net.IPAddress.Loopback, port, listen => listen.Protocols = HttpProtocols.Http2);
                break;
        }
    }
}
