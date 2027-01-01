using DotNetCloud.Modules.Email.Web.Services;
using Microsoft.JSInterop;

namespace DotNetCloud.Modules.Email.Web.Services;

/// <summary>
/// Plays the Email module UI's notification sounds in the browser through <c>js/email-sound.js</c>.
/// </summary>
public sealed class JsEmailSoundPlayer : IEmailSoundPlayer
{
    private readonly IJSRuntime _js;

    /// <summary>Initializes a new instance of the <see cref="JsEmailSoundPlayer"/> class.</summary>
    /// <param name="js">The JavaScript runtime.</param>
    public JsEmailSoundPlayer(IJSRuntime js) => _js = js;

    /// <inheritdoc />
    public async ValueTask PlayNewMailAsync()
    {
        try
        {
            await _js.InvokeVoidAsync("dotnetcloudEmailSound.playNewMail").ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or TaskCanceledException)
        {
            // Sound is best-effort: a blocked or unavailable audio device must not break polling.
        }
    }
}
