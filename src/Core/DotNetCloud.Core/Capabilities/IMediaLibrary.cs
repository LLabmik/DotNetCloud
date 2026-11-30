namespace DotNetCloud.Core.Capabilities;

/// <summary>
/// Lets a media module (Photos, Music, Video) manage the acting user's media-library scan sources
/// and run library scans, without touching the Files module or the core's settings store directly.
/// </summary>
/// <remarks>
/// <para>
/// <b>Capability tier:</b> Restricted — the install requires an explicit grant, and every call also
/// requires the user's consent to the <c>files:read</c> scope because browsing and scanning read the
/// user's file tree.
/// </para>
/// <para>
/// A module can only reach the media type it owns: the core derives "photos", "music" or "video"
/// from the authenticated module identity, never from the request, so the Photos module cannot read
/// or rewrite the user's Music sources.
/// </para>
/// <para>
/// Sources are persisted in the same per-user <c>media-library</c> settings the in-core media pages
/// use, so an existing configuration keeps working and the core's scanner remains the single place
/// that indexes media.
/// </para>
/// </remarks>
public interface IMediaLibrary : ICapabilityInterface
{
}
