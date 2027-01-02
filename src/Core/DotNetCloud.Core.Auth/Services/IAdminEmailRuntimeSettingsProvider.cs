using DotNetCloud.Core.Auth.Configuration;

namespace DotNetCloud.Core.Auth.Services;

/// <summary>
/// Provides the internal runtime view of the administrator email settings, including the
/// decrypted SMTP password. Intended for in-process senders only — never exposed over HTTP.
/// </summary>
public interface IAdminEmailRuntimeSettingsProvider
{
    /// <summary>Gets the effective runtime settings (cached for 30 seconds; last known values on DB failure).</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<AdminEmailRuntimeSettings> GetRuntimeAsync(CancellationToken cancellationToken = default);
}
