using Grpc.Core;
using Grpc.Core.Interceptors;

namespace DotNetCloud.Core.Grpc;

/// <summary>
/// Client interceptor for module→core gRPC calls: renews the ambient user assertion when it is due
/// and attaches the fresh token to the call before it is sent, so a long-lived flow keeps working
/// past the assertion's 60-second lifetime.
/// </summary>
/// <remarks>
/// <para>
/// Client-streaming and duplex-streaming calls pass through unchanged: the module API surface has
/// no client-streaming RPCs, and their request stream must be available before the call starts.
/// </para>
/// <para>
/// A failed renewal leaves the existing token in place — the call then fails with
/// <c>Unauthenticated</c> exactly as it did before renewal existed. Nothing degrades to module
/// scope.
/// </para>
/// </remarks>
public sealed class ModuleAssertionRefreshInterceptor : Interceptor
{
    private readonly ModuleAssertionRefresher? _refresher;

    /// <summary>Initializes a new <see cref="ModuleAssertionRefreshInterceptor"/>.</summary>
    /// <param name="refresher">The refresher used to renew the ambient assertion, or <see langword="null"/> to disable.</param>
    public ModuleAssertionRefreshInterceptor(ModuleAssertionRefresher? refresher)
    {
        _refresher = refresher;
    }

    /// <inheritdoc />
    public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
        TRequest request,
        ClientInterceptorContext<TRequest, TResponse> context,
        AsyncUnaryCallContinuation<TRequest, TResponse> continuation)
        where TRequest : class
        where TResponse : class
    {
        if (!NeedsRefresh())
        {
            return continuation(request, context);
        }

        AsyncUnaryCall<TResponse>? inner = null;
        async Task<AsyncUnaryCall<TResponse>> StartAsync()
        {
            var refreshed = await RefreshContextAsync(context).ConfigureAwait(false);
            inner = continuation(request, refreshed);
            return inner;
        }

        var startTask = StartAsync();
        return new AsyncUnaryCall<TResponse>(
            AwaitResponseAsync(startTask),
            AwaitHeadersAsync(startTask),
            () => inner?.GetStatus() ?? Status.DefaultCancelled,
            () => inner?.GetTrailers() ?? [],
            () => inner?.Dispose());
    }

    /// <inheritdoc />
    public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(
        TRequest request,
        ClientInterceptorContext<TRequest, TResponse> context,
        AsyncServerStreamingCallContinuation<TRequest, TResponse> continuation)
        where TRequest : class
        where TResponse : class
    {
        if (!NeedsRefresh())
        {
            return continuation(request, context);
        }

        AsyncServerStreamingCall<TResponse>? inner = null;
        async Task<AsyncServerStreamingCall<TResponse>> StartAsync()
        {
            var refreshed = await RefreshContextAsync(context).ConfigureAwait(false);
            inner = continuation(request, refreshed);
            return inner;
        }

        var startTask = StartAsync();
        return new AsyncServerStreamingCall<TResponse>(
            new DeferredStreamReader<TResponse>(startTask),
            AwaitStreamHeadersAsync(startTask),
            () => inner?.GetStatus() ?? Status.DefaultCancelled,
            () => inner?.GetTrailers() ?? [],
            () => inner?.Dispose());
    }

    private bool NeedsRefresh()
    {
        if (_refresher is null)
        {
            return false;
        }

        var holder = ModuleUserAssertionContext.Holder;
        return holder is not null && _refresher.IsDue(holder);
    }

    private async Task<ClientInterceptorContext<TRequest, TResponse>> RefreshContextAsync<TRequest, TResponse>(
        ClientInterceptorContext<TRequest, TResponse> context)
        where TRequest : class
        where TResponse : class
    {
        if (_refresher is null)
        {
            return context;
        }

        var holder = ModuleUserAssertionContext.Holder;
        if (holder is null)
        {
            return context;
        }

        var before = holder.Token;
        await _refresher.EnsureFreshAsync(holder, context.Options.CancellationToken).ConfigureAwait(false);
        var after = holder.Token;
        if (string.IsNullOrEmpty(after)
            || string.Equals(before, after, StringComparison.Ordinal))
        {
            return context;
        }

        var headers = ReplaceAssertionHeader(context.Options.Headers, after);
        return new ClientInterceptorContext<TRequest, TResponse>(
            context.Method,
            context.Host,
            context.Options.WithHeaders(headers));
    }

    private static Metadata ReplaceAssertionHeader(Metadata? headers, string token)
    {
        var updated = new Metadata();
        if (headers is not null)
        {
            foreach (var entry in headers)
            {
                if (string.Equals(entry.Key, ModuleIdentityMetadata.UserAssertionHeader, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                updated.Add(entry);
            }
        }

        updated.Add(ModuleIdentityMetadata.UserAssertionHeader, token);
        return updated;
    }

    private static async Task<TResponse> AwaitResponseAsync<TResponse>(Task<AsyncUnaryCall<TResponse>> startTask)
    {
        var call = await startTask.ConfigureAwait(false);
        return await call.ResponseAsync.ConfigureAwait(false);
    }

    private static async Task<Metadata> AwaitHeadersAsync<TResponse>(Task<AsyncUnaryCall<TResponse>> startTask)
    {
        var call = await startTask.ConfigureAwait(false);
        return await call.ResponseHeadersAsync.ConfigureAwait(false);
    }

    private static async Task<Metadata> AwaitStreamHeadersAsync<TResponse>(
        Task<AsyncServerStreamingCall<TResponse>> startTask)
    {
        var call = await startTask.ConfigureAwait(false);
        return await call.ResponseHeadersAsync.ConfigureAwait(false);
    }

    private sealed class DeferredStreamReader<T> : IAsyncStreamReader<T>
    {
        private readonly Task<AsyncServerStreamingCall<T>> _startTask;
        private IAsyncStreamReader<T>? _inner;
        private T? _current;

        public DeferredStreamReader(Task<AsyncServerStreamingCall<T>> startTask)
        {
            _startTask = startTask;
        }

        public T Current => _current!;

        public async Task<bool> MoveNext(CancellationToken cancellationToken)
        {
            _inner ??= (await _startTask.ConfigureAwait(false)).ResponseStream;
            var hasNext = await _inner.MoveNext(cancellationToken).ConfigureAwait(false);
            if (hasNext)
            {
                _current = _inner.Current;
            }

            return hasNext;
        }
    }
}
