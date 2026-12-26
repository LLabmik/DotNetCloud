using System.Threading.Channels;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Modules.AI.Services;

namespace DotNetCloud.Modules.AI.Data.Services;

/// <summary>
/// Serializes LLM inference so only one request is in flight at a time.
/// A FIFO list guarded by a lock is the authoritative queue; a single background
/// worker processes the head of the list. Cancellation while queued removes the
/// item; cancellation while processing aborts the Ollama call.
/// </summary>
public sealed class AiCompletionQueue : IAiCompletionQueue, IDisposable
{
    private readonly object _gate = new();
    private readonly List<QueueItem> _queue = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly TimeSpan _cooldown;
    private readonly Task _worker;
    private int _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="AiCompletionQueue"/> class
    /// and starts the background processing loop.
    /// </summary>
    /// <param name="cooldown">
    /// Optional delay between finishing one item and starting the next, so the LLM
    /// provider fully releases the previous generation before the next request.
    /// Defaults to 500 ms.
    /// </param>
    public AiCompletionQueue(TimeSpan? cooldown = null)
    {
        _cooldown = cooldown ?? TimeSpan.FromMilliseconds(500);

        // The loop must not inherit the ambient user assertion of whichever request happened
        // to resolve this singleton: the worker outlives that request, so every item it ran
        // would otherwise carry a stale (soon expired) assertion to the core and be rejected
        // with UNAUTHENTICATED. Each item captures its own assertion at enqueue instead.
        using (ExecutionContext.SuppressFlow())
        {
            _worker = Task.Run(ProcessLoopAsync);
        }
    }

    /// <inheritdoc />
    public AiQueuedStream EnqueueStreaming(
        Func<CancellationToken, IAsyncEnumerable<LlmResponseChunk>> work,
        CancellationToken cancellationToken)
    {
        var item = new QueueItem
        {
            Cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken),
            AssertionHolder = ModuleUserAssertionContext.Holder,
            Work = work,
            Out = Channel.CreateUnbounded<LlmResponseChunk>(
                new UnboundedChannelOptions { SingleReader = true, SingleWriter = true })
        };
        Enqueue(item);
        return new AiQueuedStream(item.Out.Reader, () => item.Position, () => item.Total);
    }

    /// <inheritdoc />
    public Task<TResult> EnqueueTaskAsync<TResult>(
        Func<CancellationToken, Task<TResult>> work,
        CancellationToken cancellationToken)
    {
        var tcs = new TaskCompletionSource<TResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var item = new QueueItem
        {
            Cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken),
            AssertionHolder = ModuleUserAssertionContext.Holder,
            TaskWork = async token =>
            {
                try
                {
                    tcs.TrySetResult(await work(token).ConfigureAwait(false));
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            }
        };

        // If the caller cancels while queued, the item is removed and never runs —
        // complete the returned task with cancellation so the caller doesn't hang. Capture the
        // token so the callback survives the item's CTS being disposed afterwards.
        var cancelToken = item.Cts.Token;
        cancelToken.Register(() => tcs.TrySetCanceled(cancelToken));

        Enqueue(item);
        return tcs.Task;
    }

    /// <inheritdoc />
    public Task EnqueueBackgroundAsync(
        Func<CancellationToken, Task> work,
        CancellationToken cancellationToken = default)
        => EnqueueBackground(work, cancellationToken).Completion;

    /// <inheritdoc />
    public AiQueuedBackground EnqueueBackground(
        Func<CancellationToken, Task> work,
        CancellationToken cancellationToken = default)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var item = new QueueItem
        {
            IsBackground = true,
            Cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken),
            AssertionHolder = ModuleUserAssertionContext.Holder,
            TaskWork = async token =>
            {
                try
                {
                    await work(token).ConfigureAwait(false);
                    tcs.TrySetResult();
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            }
        };

        var cancelToken = item.Cts.Token;
        cancelToken.Register(() => tcs.TrySetCanceled(cancelToken));

        Enqueue(item);
        return new AiQueuedBackground(tcs.Task, () => item.Position, () => item.Total);
    }

    private void Enqueue(QueueItem item)
    {
        lock (_gate)
        {
            _queue.Add(item);
            RecomputeLocked();
            _signal.Release();
        }

        // Remove from the queue if the caller cancels before its turn, and complete the
        // streaming reader so a waiting consumer cannot hang on a channel nobody will write to.
        var token = item.Cts.Token;
        token.Register(() =>
        {
            var removed = false;
            lock (_gate)
            {
                if (!item.Started && _queue.Remove(item))
                {
                    RecomputeLocked();
                    removed = true;
                }
            }

            if (removed)
            {
                item.Out?.Writer.TryComplete(new OperationCanceledException(token));
                DisposeItem(item);
            }
        });
    }

    private void RecomputeLocked()
    {
        var position = 1;
        foreach (var item in _queue)
        {
            if (!item.IsBackground)
            {
                item.Position = position++;
            }
        }

        var interactiveTotal = position - 1;
        var backgroundTotal = 0;
        foreach (var item in _queue)
        {
            if (item.IsBackground)
            {
                backgroundTotal++;
            }
        }

        var total = interactiveTotal + backgroundTotal;
        var backgroundPosition = interactiveTotal + 1;
        foreach (var item in _queue)
        {
            if (item.IsBackground)
            {
                item.Position = backgroundPosition++;
                item.Total = total;
            }
            else
            {
                item.Total = interactiveTotal;
            }
        }
    }

    private QueueItem? TakeNextLocked()
    {
        // Drop any item that was cancelled before it could start.
        for (var i = _queue.Count - 1; i >= 0; i--)
        {
            if (!_queue[i].Started && _queue[i].Cts.IsCancellationRequested)
            {
                var dropped = _queue[i];
                _queue.RemoveAt(i);
                dropped.Out?.Writer.TryComplete(new OperationCanceledException(dropped.Cts.Token));
                DisposeItem(dropped);
            }
        }

        if (_queue.Count == 0)
        {
            return null;
        }

        // Interactive work always wins over a queued background item. A background item runs
        // only when it is the only thing left in the queue.
        var index = _queue.FindIndex(item => !item.IsBackground);
        if (index < 0)
        {
            index = 0;
        }

        var next = _queue[index];
        _queue.RemoveAt(index);
        next.Started = true;
        RecomputeLocked();
        return next;
    }

    private async Task ProcessLoopAsync()
    {
        while (!_shutdown.IsCancellationRequested)
        {
            try
            {
                await _signal.WaitAsync(_shutdown.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            QueueItem? item;
            lock (_gate)
            {
                item = TakeNextLocked();
                if (item is null)
                {
                    continue;
                }
            }

            try
            {
                // Run the item under the assertion its caller was serving, so the core
                // calls it makes still name the right user (and not this worker's own
                // launch-time context). The holder is shared with the caller's request, so a
                // keep-alive renewal made while the item was queued is visible here.
                using var assertionScope = ModuleUserAssertionContext.SetHolder(item.AssertionHolder);

                if (item.Out is not null)
                {
                    // Generating marker, then content chunks.
                    await item.Out.Writer.WriteAsync(new LlmResponseChunk
                    {
                        Model = string.Empty,
                        Content = string.Empty,
                        Status = LlmStreamStatus.Generating,
                        Done = false
                    }, item.Cts.Token);

                    await foreach (var chunk in item.Work!(item.Cts.Token))
                    {
                        await item.Out.Writer.WriteAsync(chunk, item.Cts.Token);
                    }
                }
                else
                {
                    await item.TaskWork!(item.Cts.Token);
                }
            }
            catch (OperationCanceledException)
            {
                // Cancelled — nothing to do.
            }
            catch (Exception ex)
            {
                // Log is not available here; fail the stream gracefully with the error.
                item.Out?.Writer.TryComplete(ex);
            }
            finally
            {
                item.Out?.Writer.TryComplete();
                DisposeItem(item);
            }

            // Small cooldown between requests so the LLM provider fully releases the
            // previous generation before the next one starts (avoids back-to-back
            // teardown races that can leave the provider in a stuck state).
            try
            {
                await Task.Delay(_cooldown, _shutdown.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>Disposes an item's cancellation source once nothing can use it any more.</summary>
    private static void DisposeItem(QueueItem item)
    {
        try
        {
            item.Cts.Dispose();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed by the other cancellation path.
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _shutdown.Cancel();

        // Wait for the worker to observe the shutdown before releasing its primitives. An in-flight
        // generation is not cancelled by shutdown, so the release is deferred until it exits rather
        // than disposing a semaphore the worker may still be waiting on.
        _ = _worker.ContinueWith(
            _ =>
            {
                _shutdown.Dispose();
                _signal.Dispose();
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private sealed class QueueItem
    {
        public CancellationTokenSource Cts { get; init; } = null!;
        public bool Started;
        public bool IsBackground;
        public int Position = 1;
        public int Total = 1;
        public Channel<LlmResponseChunk>? Out;
        public ModuleUserAssertionHolder? AssertionHolder { get; init; }
        public Func<CancellationToken, IAsyncEnumerable<LlmResponseChunk>>? Work;
        public Func<CancellationToken, Task>? TaskWork;
    }
}
