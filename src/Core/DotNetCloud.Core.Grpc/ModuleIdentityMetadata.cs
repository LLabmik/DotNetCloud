using Grpc.Core;

namespace DotNetCloud.Core.Grpc;

/// <summary>
/// Builds the gRPC metadata that identifies a module host to the core process.
/// </summary>
/// <remarks>
/// <para>
/// A module identifier on its own is not proof of identity — any process that can reach the
/// core's loopback gRPC listener could present an arbitrary <c>dnc-module-id</c>. The process
/// supervisor therefore mints a unique per-module token when it launches a module host and
/// hands it over in the <see cref="ModuleTokenEnvironmentVariable"/> environment variable.
/// The module must echo that token back in <see cref="ModuleTokenHeader"/> on every call to
/// the core, and the core rejects any call whose token does not match the one it issued.
/// </para>
/// <para>
/// Module hosts should always build their outbound metadata with <see cref="Create"/> so the
/// credential is attached consistently.
/// </para>
/// </remarks>
public static class ModuleIdentityMetadata
{
    /// <summary>The metadata key carrying the module identifier.</summary>
    public const string ModuleIdHeader = "dnc-module-id";

    /// <summary>The metadata key carrying the supervisor-issued module token.</summary>
    public const string ModuleTokenHeader = "dnc-module-token";

    /// <summary>
    /// The environment variable used by developer runs to hand a module host its token.
    /// The supervisor now writes the token to the child's standard input instead, because an
    /// environment variable is readable by every process running as the same OS user.
    /// </summary>
    public const string ModuleTokenEnvironmentVariable = "DOTNETCLOUD_MODULE_TOKEN";

    /// <summary>
    /// Non-secret marker set by the supervisor when it delivers the token on the child's stdin.
    /// Without it a host started by a test harness or container would block reading stdin.
    /// </summary>
    public const string ModuleTokenStdinEnvironmentVariable = "DOTNETCLOUD_MODULE_TOKEN_STDIN";

    private static string? _moduleToken;
    private static int _stdinReadAttempted;

    /// <summary>
    /// Returns the supervisor-issued module token, if one has been provided.
    /// </summary>
    public static string? GetModuleToken() =>
        _moduleToken ?? Environment.GetEnvironmentVariable(ModuleTokenEnvironmentVariable);

    /// <summary>
    /// Reads the module token from the first line of standard input when the host was launched by
    /// the supervisor. Safe to call more than once; a no-op for developer runs and the core.
    /// </summary>
    public static void ReadTokenFromStandardInputIfNeeded()
    {
        if (_moduleToken is not null)
            return;

        if (Environment.GetEnvironmentVariable(ModuleTokenEnvironmentVariable) is { Length: > 0 })
            return;

        if (Interlocked.Exchange(ref _stdinReadAttempted, 1) != 0)
            return;

        try
        {
            // Only the supervisor sets this marker. A test harness or container may redirect
            // stdin without ever writing or closing it, and ReadLine would then block startup.
            if (!string.Equals(
                    Environment.GetEnvironmentVariable(ModuleTokenStdinEnvironmentVariable),
                    "1",
                    StringComparison.Ordinal)
                || !Console.IsInputRedirected)
            {
                return;
            }

            var line = Console.In.ReadLine();
            if (!string.IsNullOrWhiteSpace(line))
                _moduleToken = line.Trim();
        }
        catch (IOException)
        {
            // No stdin (developer run, or the pipe closed); fall back to the environment.
        }
    }

    /// <summary>
    /// The metadata key carrying a core-signed assertion of the end user a module is acting for.
    /// </summary>
    public const string UserAssertionHeader = "dnc-user-assertion";

    /// <summary>
    /// The request header carrying the core-signed read-only anonymous-share assertion.
    /// </summary>
    public const string AnonymousShareAssertionHeader = "X-Dnc-Anonymous-Share";

    /// <summary>
    /// The environment variable carrying the core's public assertion-signing key, so a module can
    /// verify a user assertion without being able to mint one.
    /// </summary>
    public const string AssertionPublicKeyEnvironmentVariable = "DOTNETCLOUD_ASSERTION_PUBLIC_KEY";

    /// <summary>The environment variable carrying the module id the supervisor launched.</summary>
    public const string ModuleIdEnvironmentVariable = "DOTNETCLOUD_MODULE_ID";

    /// <summary>The environment variable carrying the core's gRPC endpoint.</summary>
    public const string CoreEndpointEnvironmentVariable = "DOTNETCLOUD_CORE_ENDPOINT";

    /// <summary>
    /// The environment variable carrying the base address of the core's internal JSON module facade
    /// (for example <c>http://localhost:5000/internal/moduleapi/v1/</c>), so a module backend written
    /// without a gRPC client can still reach the same API and the same enforcement.
    /// </summary>
    /// <remarks>
    /// Declared here rather than in the SDK because the supervisor (core) writes the value and the
    /// SDK (module) reads it; a second literal is how a rename silently stops working.
    /// </remarks>
    public const string CoreRestEndpointEnvironmentVariable = "DOTNETCLOUD_CORE_REST_ENDPOINT";

    /// <summary>
    /// Creates the metadata for a core call originating from <paramref name="moduleId"/>,
    /// including the supervisor-issued token when one is present in the environment.
    /// </summary>
    /// <param name="moduleId">The module identifier reported to the core.</param>
    /// <param name="userAssertion">
    /// A core-signed assertion for the end user being acted for, when the call is user-scoped.
    /// </param>
    /// <returns>The populated gRPC metadata.</returns>
    public static Metadata Create(string moduleId, string? userAssertion = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        var metadata = new Metadata { { ModuleIdHeader, moduleId } };

        var token = GetModuleToken();
        if (!string.IsNullOrEmpty(token))
        {
            metadata.Add(ModuleTokenHeader, token);
        }

        if (!string.IsNullOrEmpty(userAssertion))
        {
            metadata.Add(UserAssertionHeader, userAssertion);
        }
        else if (!string.IsNullOrEmpty(ModuleUserAssertionContext.Current))
        {
            // Ambient assertion for the flow currently being served. This is what lets existing
            // capability call sites carry the end-user identity without taking a new parameter.
            metadata.Add(UserAssertionHeader, ModuleUserAssertionContext.Current);
        }

        return metadata;
    }
}
