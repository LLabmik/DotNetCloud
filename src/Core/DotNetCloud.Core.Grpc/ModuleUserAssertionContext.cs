namespace DotNetCloud.Core.Grpc;

/// <summary>
/// A mutable holder for the core-signed user assertion on a logical flow. Renewal updates the
/// holder in place, so every task that shares it — the current request and, for example, an AI
/// queue item captured at enqueue — sees the fresh token without re-threading the assertion.
/// </summary>
public sealed class ModuleUserAssertionHolder
{
    private string? _token;
    private int _renewing;

    /// <summary>Initializes an empty holder.</summary>
    public ModuleUserAssertionHolder()
    {
    }

    /// <summary>Initializes a holder carrying <paramref name="token"/>.</summary>
    /// <param name="token">The assertion token.</param>
    public ModuleUserAssertionHolder(string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        _token = token;
    }

    /// <summary>Gets the current assertion token, if any.</summary>
    public string? Token => Volatile.Read(ref _token);

    /// <summary>Replaces the holder's token after a successful renewal.</summary>
    /// <param name="token">The fresh assertion token.</param>
    public void Update(string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        Volatile.Write(ref _token, token);
    }

    /// <summary>
    /// Tries to claim the single-flight renewal slot for this holder.
    /// </summary>
    /// <returns><see langword="true"/> when the caller owns the renewal; release it with <see cref="EndRenewal"/>.</returns>
    public bool TryBeginRenewal() => Interlocked.CompareExchange(ref _renewing, 1, 0) == 0;

    /// <summary>Releases the renewal slot.</summary>
    public void EndRenewal() => Volatile.Write(ref _renewing, 0);
}

/// <summary>
/// Carries the core-signed user assertion for the work currently executing on this logical flow.
/// </summary>
/// <remarks>
/// <para>
/// A module hosts many users' requests concurrently, so the assertion cannot be a static or
/// container-scoped value — it is per-request state. <see cref="AsyncLocal{T}"/> gives it the
/// right lifetime, and <see cref="ModuleIdentityMetadata.Create"/> reads it automatically, which
/// means every existing module→core capability call starts carrying the user's identity without
/// threading a parameter through each service.
/// </para>
/// <para>
/// The value in the AsyncLocal is a mutable <see cref="ModuleUserAssertionHolder"/> rather than a
/// string: a renewal (or keep-alive refresh) updates the holder in place, so a task that captured
/// the holder — the AI completion queue item — still reads the fresh token when it runs later.
/// </para>
/// <para>
/// Background work has no ambient assertion, so it calls the core as the module itself. That is
/// the intended outcome: nothing a module starts on its own timer may name a user.
/// </para>
/// </remarks>
public static class ModuleUserAssertionContext
{
    private static readonly AsyncLocal<ModuleUserAssertionHolder?> CurrentHolder = new();

    /// <summary>
    /// Gets the assertion for the current logical flow, or <see langword="null"/> when the flow is
    /// not acting for an end user.
    /// </summary>
    public static string? Current => CurrentHolder.Value?.Token;

    /// <summary>
    /// Gets the mutable holder for the current logical flow, or <see langword="null"/> when the
    /// flow is not acting for an end user.
    /// </summary>
    public static ModuleUserAssertionHolder? Holder => CurrentHolder.Value;

    /// <summary>
    /// Sets the assertion for the current logical flow, returning a handle that restores the
    /// previous value when disposed. Creates a fresh holder for the supplied token.
    /// </summary>
    /// <param name="assertion">The assertion token, or <see langword="null"/> to clear it.</param>
    /// <returns>A scope that restores the prior value.</returns>
    public static IDisposable Set(string? assertion) =>
        SetHolder(string.IsNullOrEmpty(assertion) ? null : new ModuleUserAssertionHolder(assertion));

    /// <summary>
    /// Publishes an existing holder as the assertion source for the current logical flow. Used by
    /// background workers that captured a holder earlier (for example an AI queue item).
    /// </summary>
    /// <param name="holder">The holder to publish, or <see langword="null"/> to clear it.</param>
    /// <returns>A scope that restores the prior holder.</returns>
    public static IDisposable SetHolder(ModuleUserAssertionHolder? holder)
    {
        var previous = CurrentHolder.Value;
        CurrentHolder.Value = holder;
        return new Restore(previous);
    }

    private sealed class Restore : IDisposable
    {
        private readonly ModuleUserAssertionHolder? _previous;
        private bool _disposed;

        public Restore(ModuleUserAssertionHolder? previous) => _previous = previous;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            CurrentHolder.Value = _previous;
            _disposed = true;
        }
    }
}
