namespace DotNetCloud.CLI.Infrastructure;

/// <summary>
/// Resolves the base URL of the server the CLI talks to.
/// </summary>
internal static class ServerEndpoint
{
    /// <summary>
    /// Resolves the configured server, falling back to the loopback port the CLI and the development
    /// server use by default.
    /// </summary>
    /// <returns>A base URL with no trailing slash.</returns>
    public static string ResolveBaseUrl()
    {
        var configuration = ServiceProviderFactory.BuildCliConfiguration();
        var configured = configuration["Server:BaseUrl"] ?? configuration["Store:PublicBaseUrl"];

        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured.TrimEnd('/');
        }

        var port = configuration["HttpPort"];
        return int.TryParse(port, out var parsed) && parsed > 0
            ? $"http://localhost:{parsed}"
            : "http://localhost:5080";
    }
}
