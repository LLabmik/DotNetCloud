using System.Net;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Core.Modules.Supervisor;
using DotNetCloud.Core.Server.Supervisor;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Yarp.ReverseProxy.Forwarder;

namespace DotNetCloud.Core.Server.Proxy;

/// <summary>
/// Exposes the Music module's Subsonic REST surface at <c>/rest/**</c>.
/// </summary>
/// <remarks>
/// <para>
/// Unlike <c>/api/v1/**</c>, this route is intentionally anonymous at the proxy: Subsonic clients
/// authenticate per request with <c>u=</c> plus either <c>p=</c> or <c>t=</c>/<c>s=</c>. The
/// controller forwards those values to the core's SubsonicAuth RPC and fails closed. No core
/// session cookie or assertion is forwarded, so a browser session cannot be replayed through it.
/// </para>
/// <para>
/// The response cap matches the module UI plane: audio streams may be large, ordinary responses
/// are not.
/// </para>
/// </remarks>
internal static class SubsonicProxy
{
    /// <summary>The module that owns the Subsonic endpoints.</summary>
    internal const string MusicModuleId = "dotnetcloud.music";

    /// <summary>
    /// Maps <c>/rest/{**catchAll}</c> to the Music module host.
    /// </summary>
    /// <param name="app">The web application.</param>
    public static void MapSubsonicProxy(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var supervisor = app.Services.GetRequiredService<IProcessSupervisor>();
        var forwarder = app.Services.GetRequiredService<IHttpForwarder>();
        var invokerCache = app.Services.GetRequiredService<ModuleHttpInvokerCache>();
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("SubsonicProxy");

        async Task HandleAsync(HttpContext context)
        {
            var moduleInfo = supervisor.GetModuleInfo(MusicModuleId);
            if (moduleInfo?.GrpcEndpoint is null || moduleInfo.Status != ModuleProcessStatus.Running)
            {
                if (!context.Response.HasStarted)
                {
                    context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                }

                return;
            }

            var (destinationPrefix, invoker) = invokerCache.Resolve(MusicModuleId, moduleInfo.GrpcEndpoint);

            var originalBody = context.Response.Body;
            await using var capped = new CappedResponseStream(
                originalBody,
                () => ModuleAppProxy.ResolveResponseCap(context.Response.ContentType));
            context.Response.Body = capped;

            try
            {
                var error = await forwarder.SendAsync(
                    context,
                    destinationPrefix,
                    invoker,
                    new ForwarderRequestConfig
                    {
                        ActivityTimeout = TimeSpan.FromMinutes(5),
                        Version = HttpVersion.Version20,
                        VersionPolicy = HttpVersionPolicy.RequestVersionOrHigher,
                    },
                    SubsonicProxyTransformer.Instance);

                if (error != ForwarderError.None && !context.Response.HasStarted)
                {
                    var errorFeature = context.GetForwarderErrorFeature();
                    logger.LogWarning(
                        errorFeature?.Exception,
                        "Subsonic proxy failure for {Path}: {Error}",
                        LogSanitizer.Sanitize(context.Request.Path.ToString()),
                        error);

                    context.Response.StatusCode = StatusCodes.Status502BadGateway;
                }
            }
            finally
            {
                await capped.FlushAsync(context.RequestAborted);
                context.Response.Body = originalBody;
            }
        }

        app.MapMethods(
            "/rest/{**catchAll}",
            ["GET", "HEAD", "POST", "PUT", "DELETE", "OPTIONS"],
            HandleAsync);
    }

    /// <summary>
    /// Forwards the request as-is but drops every core credential before it reaches the module.
    /// </summary>
    internal sealed class SubsonicProxyTransformer : HttpTransformer
    {
        /// <summary>Shared instance.</summary>
        public static readonly SubsonicProxyTransformer Instance = new();

        private static readonly string[] StrippedHeaders =
        [
            "Cookie",
            "Cookie2",
            "Authorization",
            "Proxy-Authorization",
            "X-Forwarded-User",
            ModuleIdentityMetadata.UserAssertionHeader,
            ModuleIdentityMetadata.ModuleIdHeader,
            ModuleIdentityMetadata.ModuleTokenHeader,
        ];

        /// <inheritdoc />
        public override async ValueTask TransformRequestAsync(
            HttpContext httpContext,
            HttpRequestMessage proxyRequest,
            string destinationPrefix,
            CancellationToken cancellationToken)
        {
            await base.TransformRequestAsync(httpContext, proxyRequest, destinationPrefix, cancellationToken);

            foreach (var header in StrippedHeaders)
            {
                proxyRequest.Headers.Remove(header);
            }

            proxyRequest.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");
        }
    }
}
