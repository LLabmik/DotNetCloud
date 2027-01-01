namespace DotNetCloud.Modules.Email.Web.Services;

/// <summary>
/// Plays the Email module UI's notification sounds.
/// </summary>
/// <remarks>
/// The state machine stays testable without a browser: <see cref="EmailState"/> asks this abstraction
/// to play the new-mail sound, the WebAssembly host supplies the JavaScript implementation and tests
/// supply a recorder.
/// </remarks>
public interface IEmailSoundPlayer
{
    /// <summary>
    /// Plays the new-mail notification once. Implementations must never throw: sound is best-effort
    /// and a blocked audio device must not break polling.
    /// </summary>
    /// <returns>A task that completes when the play request was issued.</returns>
    ValueTask PlayNewMailAsync();
}

/// <summary>
/// A player that does nothing, used when no browser audio is available (tests, design-time).
/// </summary>
public sealed class NullEmailSoundPlayer : IEmailSoundPlayer
{
    /// <summary>Gets the shared instance.</summary>
    public static NullEmailSoundPlayer Instance { get; } = new();

    /// <inheritdoc />
    public ValueTask PlayNewMailAsync() => ValueTask.CompletedTask;
}
