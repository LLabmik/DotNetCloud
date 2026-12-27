using System.Diagnostics;
using System.Runtime.CompilerServices;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Modules.AI.Data.Services;
using DotNetCloud.Modules.AI.Services;

namespace DotNetCloud.Modules.AI.Tests;

/// <summary>
/// Tests for <see cref="AiCompletionQueue"/> — the FIFO serializer for LLM inference.
/// </summary>
[TestClass]
public class AiCompletionQueueTests
{
    [TestMethod]
    public async Task EnqueueStreaming_ProcessesWorkSequentially()
    {
        using var queue = new AiCompletionQueue();

        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var e1 = queue.EnqueueStreaming(
            ct => GatedChunks(firstStarted, firstRelease, ct), CancellationToken.None);
        var e2 = queue.EnqueueStreaming(
            ct => TrackingChunks(secondStarted, "two"), CancellationToken.None);

        // The first request starts; the second must not run until the first completes.
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsFalse(secondStarted.Task.IsCompleted, "Second request must wait for the first.");

        firstRelease.TrySetResult();
        await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await DrainAsync(e1);
        await DrainAsync(e2);
    }

    [TestMethod]
    public async Task EnqueueStreaming_ReportsPositionAndTotal()
    {
        using var queue = new AiCompletionQueue();

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // First request blocks the worker; the next two queue behind it.
        var e1 = queue.EnqueueStreaming(ct => GatedChunks(started, release, ct), CancellationToken.None);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var e2 = queue.EnqueueStreaming(ct => EmptyChunks(), CancellationToken.None);
        var e3 = queue.EnqueueStreaming(ct => EmptyChunks(), CancellationToken.None);

        // e1 is in-flight (removed from the list), so the waiting entries show 1,2 of 2.
        Assert.AreEqual(1, e2.Position);
        Assert.AreEqual(2, e3.Position);
        Assert.AreEqual(2, e2.Total);
        Assert.AreEqual(2, e3.Total);

        release.TrySetResult();
        await DrainAsync(e1);
        await DrainAsync(e2);
        await DrainAsync(e3);
    }

    [TestMethod]
    public async Task EnqueueStreaming_CancelledWhileQueued_IsRemoved()
    {
        using var queue = new AiCompletionQueue();

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelledRan = false;

        var e1 = queue.EnqueueStreaming(ct => GatedChunks(started, release, ct), CancellationToken.None);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        using var cts = new CancellationTokenSource();
        var e2 = queue.EnqueueStreaming(
            ct =>
            {
                cancelledRan = true;
                return EmptyChunks();
            },
            cts.Token);
        var e3 = queue.EnqueueStreaming(ct => EmptyChunks(), CancellationToken.None);

        Assert.AreEqual(1, e2.Position);
        Assert.AreEqual(2, e3.Position);

        // Cancelling the queued request removes it from the queue and advances the next.
        cts.Cancel();

        Assert.AreEqual(1, e3.Position);
        Assert.AreEqual(1, e3.Total);
        Assert.IsFalse(cancelledRan, "Cancelled request must never run.");

        release.TrySetResult();
        await DrainAsync(e1);
        await DrainAsync(e3);
    }

    [TestMethod]
    public async Task EnqueueStreaming_CancelledWhileQueued_CompletesTheReader()
    {
        using var queue = new AiCompletionQueue();

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = queue.EnqueueStreaming(ct => GatedChunks(started, release, ct), CancellationToken.None);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        using var cts = new CancellationTokenSource();
        var queued = queue.EnqueueStreaming(ct => EmptyChunks(), cts.Token);

        cts.Cancel();

        // The reader must observe the cancellation instead of waiting forever for a writer that
        // will never run.
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(
            async () => await queued.Reader.WaitToReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));

        release.TrySetResult();
        await DrainAsync(first);
    }

    [TestMethod]
    public async Task Dispose_WhileGenerationInFlight_DoesNotThrow()
    {
        var queue = new AiCompletionQueue();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entry = queue.EnqueueStreaming(ct => GatedChunks(started, release, ct), CancellationToken.None);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Disposing while the worker is mid-generation must not dispose primitives it still uses.
        queue.Dispose();
        release.TrySetResult();
        await DrainAsync(entry);
    }

    [TestMethod]
    public async Task EnqueueTaskAsync_ReturnsResult()
    {
        using var queue = new AiCompletionQueue();

        var result = await queue.EnqueueTaskAsync(ct => Task.FromResult(42), CancellationToken.None);

        Assert.AreEqual(42, result);
    }

    [TestMethod]
    public async Task EnqueueTaskAsync_SerializesWithStreamingWork()
    {
        using var queue = new AiCompletionQueue();

        var streamStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var streamRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var taskRan = false;

        var entry = queue.EnqueueStreaming(ct => GatedChunks(streamStarted, streamRelease, ct), CancellationToken.None);
        await streamStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var task = queue.EnqueueTaskAsync(
            ct =>
            {
                taskRan = true;
                return Task.FromResult(7);
            },
            CancellationToken.None);

        // The task must wait until the streaming request finishes.
        Assert.IsFalse(task.IsCompleted, "Task work must wait behind streaming work.");

        streamRelease.TrySetResult();
        var value = await task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(7, value);
        Assert.IsTrue(taskRan);

        await DrainAsync(entry);
    }

    [TestMethod]
    public async Task EnqueueTaskAsync_CancelledWhileQueued_IsCancelled()
    {
        using var queue = new AiCompletionQueue();

        var streamStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var streamRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Block the worker with a streaming request so the task stays queued.
        var entry = queue.EnqueueStreaming(ct => GatedChunks(streamStarted, streamRelease, ct), CancellationToken.None);
        await streamStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        using var cts = new CancellationTokenSource();
        var task = queue.EnqueueTaskAsync(ct => Task.FromResult(1), cts.Token);

        cts.Cancel();

        await Assert.ThrowsExactlyAsync<TaskCanceledException>(() => task);

        streamRelease.TrySetResult();
        await DrainAsync(entry);
    }

    [TestMethod]
    public async Task EnqueueStreaming_AppliesCooldownBetweenItems()
    {
        using var queue = new AiCompletionQueue(TimeSpan.FromMilliseconds(200));

        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var e1 = queue.EnqueueStreaming(ct => GatedChunks(firstStarted, firstRelease, ct), CancellationToken.None);
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var e2 = queue.EnqueueStreaming(ct => TrackingChunks(secondStarted, "two"), CancellationToken.None);

        var sw = Stopwatch.StartNew();
        firstRelease.TrySetResult();
        await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        sw.Stop();

        Assert.IsTrue(
            sw.ElapsedMilliseconds >= 150,
            $"Second request should start only after the cooldown (elapsed: {sw.ElapsedMilliseconds} ms).");

        await DrainAsync(e1);
        await DrainAsync(e2);
    }
    [TestMethod]
    public async Task EnqueueBackgroundAsync_RunsWhenQueueIsIdle()
    {
        using var queue = new AiCompletionQueue(TimeSpan.Zero);
        var ran = false;

        await queue.EnqueueBackgroundAsync(_ =>
        {
            ran = true;
            return Task.CompletedTask;
        }).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.IsTrue(ran);
    }

    [TestMethod]
    public async Task EnqueueBackgroundAsync_NeverJumpsAnInteractiveItem()
    {
        using var queue = new AiCompletionQueue(TimeSpan.Zero);

        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backgroundStarted = false;

        var e1 = queue.EnqueueStreaming(ct => GatedChunks(firstStarted, firstRelease, ct), CancellationToken.None);
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var background = queue.EnqueueBackgroundAsync(_ =>
        {
            backgroundStarted = true;
            return Task.CompletedTask;
        });
        var e2 = queue.EnqueueStreaming(ct => GatedChunks(secondStarted, secondRelease, ct), CancellationToken.None);

        firstRelease.TrySetResult();
        await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // e2 is still gated, so the worker cannot reach the queued background item until secondRelease
        // is set: the assertion holds wherever this continuation lands on the thread pool. (With a
        // self-completing e2 the worker could finish it and start the background item before this
        // line ran, which made the test flaky under load.)
        Assert.IsFalse(backgroundStarted, "A queued background item must not jump an interactive item.");

        secondRelease.TrySetResult();
        await DrainAsync(e1);
        await DrainAsync(e2);
        await background.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(backgroundStarted);
    }

    [TestMethod]
    public async Task EnqueueBackgroundAsync_IsNotCountedInInteractivePositions()
    {
        using var queue = new AiCompletionQueue(TimeSpan.Zero);

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var e1 = queue.EnqueueStreaming(ct => GatedChunks(started, release, ct), CancellationToken.None);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var background = queue.EnqueueBackgroundAsync(_ => Task.CompletedTask);
        var e2 = queue.EnqueueStreaming(ct => EmptyChunks(), CancellationToken.None);
        var e3 = queue.EnqueueStreaming(ct => EmptyChunks(), CancellationToken.None);

        Assert.AreEqual(1, e2.Position);
        Assert.AreEqual(2, e3.Position);
        Assert.AreEqual(2, e2.Total);

        release.TrySetResult();
        await DrainAsync(e1);
        await DrainAsync(e2);
        await DrainAsync(e3);
        await background.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [TestMethod]
    public async Task EnqueueBackgroundAsync_CancelledWhileQueued_IsCancelled()
    {
        using var queue = new AiCompletionQueue(TimeSpan.Zero);

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var e1 = queue.EnqueueStreaming(ct => GatedChunks(started, release, ct), CancellationToken.None);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        using var cts = new CancellationTokenSource();
        var background = queue.EnqueueBackgroundAsync(_ => Task.CompletedTask, cts.Token);

        cts.Cancel();

        await Assert.ThrowsExactlyAsync<TaskCanceledException>(() => background);

        release.TrySetResult();
        await DrainAsync(e1);
    }
    [TestMethod]
    public async Task EnqueueStreaming_RunsUnderTheEnqueuingAssertion()
    {
        using var queue = new AiCompletionQueue(TimeSpan.Zero);
        var observed = new TaskCompletionSource<string?>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        AiQueuedStream entry;
        using (ModuleUserAssertionContext.Set("assertion-A"))
        {
            entry = queue.EnqueueStreaming(
                ct => CaptureAssertionChunks(observed, ct), CancellationToken.None);
        }

        // The request's flow has moved on; queued work must still see its assertion.
        Assert.IsNull(ModuleUserAssertionContext.Current);

        await DrainAsync(entry);
        Assert.AreEqual(
            "assertion-A",
            await observed.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [TestMethod]
    public async Task EnqueueStreaming_SeesTokenRenewedWhileQueued()
    {
        using var queue = new AiCompletionQueue(TimeSpan.Zero);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = queue.EnqueueStreaming(ct => GatedChunks(started, release, ct), CancellationToken.None);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var observed = new TaskCompletionSource<string?>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        AiQueuedStream second;
        using (ModuleUserAssertionContext.Set("token-expiring"))
        {
            second = queue.EnqueueStreaming(ct => CaptureAssertionChunks(observed, ct), CancellationToken.None);

            // A keep-alive renewal while the item waits updates the shared holder in place.
            ModuleUserAssertionContext.Holder!.Update("token-renewed");
        }

        release.TrySetResult();
        await DrainAsync(first);
        await DrainAsync(second);

        Assert.AreEqual(
            "token-renewed",
            await observed.Task.WaitAsync(TimeSpan.FromSeconds(5)),
            "A queued item must observe a token renewed while it waited.");
    }

    [TestMethod]
    public async Task QueueCreatedInsideAnAssertionFlow_DoesNotLeakItToLaterItems()
    {
        AiCompletionQueue queue;
        using (ModuleUserAssertionContext.Set("request-that-created-the-queue"))
        {
            queue = new AiCompletionQueue(TimeSpan.Zero);
        }

        using (queue)
        {
            var observed = new TaskCompletionSource<string?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var entry = queue.EnqueueStreaming(
                ct => CaptureAssertionChunks(observed, ct), CancellationToken.None);

            await DrainAsync(entry);

            // An item enqueued with no ambient assertion must run as the module, not under the
            // stale assertion of whichever request happened to construct the singleton queue.
            Assert.IsNull(await observed.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────

    [TestMethod]
    public async Task EnqueueBackground_ReportsPositionAfterInteractiveItems()
    {
        using var queue = new AiCompletionQueue(TimeSpan.Zero);

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var e1 = queue.EnqueueStreaming(ct => GatedChunks(started, release, ct), CancellationToken.None);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var background = queue.EnqueueBackground(_ => Task.CompletedTask);
        var e2 = queue.EnqueueStreaming(ct => EmptyChunks(), CancellationToken.None);

        Assert.AreEqual(2, background.Position);
        Assert.AreEqual(2, background.Total);
        Assert.AreEqual(1, e2.Position);
        Assert.AreEqual(1, e2.Total);

        release.TrySetResult();
        await DrainAsync(e1);
        await DrainAsync(e2);
        await background.Completion.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static async IAsyncEnumerable<LlmResponseChunk> CaptureAssertionChunks(
        TaskCompletionSource<string?> observed,
        [EnumeratorCancellation] CancellationToken ct)
    {
        observed.TrySetResult(ModuleUserAssertionContext.Current);
        yield return new LlmResponseChunk { Model = "m", Content = "x", Done = false };
        yield return new LlmResponseChunk { Model = "m", Content = "", Done = true };
        await Task.CompletedTask;
    }

    private static async IAsyncEnumerable<LlmResponseChunk> GatedChunks(
        TaskCompletionSource started,
        TaskCompletionSource release,
        [EnumeratorCancellation] CancellationToken ct)
    {
        started.TrySetResult();
        await release.Task.WaitAsync(ct);
        yield return new LlmResponseChunk { Model = "m", Content = "hi", Done = false };
        yield return new LlmResponseChunk { Model = "m", Content = "", Done = true };
    }

    private static async IAsyncEnumerable<LlmResponseChunk> TrackingChunks(
        TaskCompletionSource started,
        string content)
    {
        started.TrySetResult();
        yield return new LlmResponseChunk { Model = "m", Content = content, Done = false };
        yield return new LlmResponseChunk { Model = "m", Content = "", Done = true };
        await Task.CompletedTask;
    }

    private static async IAsyncEnumerable<LlmResponseChunk> EmptyChunks()
    {
        yield return new LlmResponseChunk { Model = "m", Content = "", Done = true };
        await Task.CompletedTask;
    }

    private static async Task DrainAsync(AiQueuedStream entry)
    {
        await foreach (var _ in entry.Reader.ReadAllAsync())
        {
        }
    }
}
