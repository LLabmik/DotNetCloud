namespace DotNetCloud.Core.Capabilities;

/// <summary>
/// Lets a module create, rotate and revoke core-issued, read-only anonymous share links for its own
/// resources.
/// </summary>
/// <remarks>
/// <para>
/// <b>Capability tier:</b> Restricted — the install requires an explicit grant. Every call needs a
/// verified end-user assertion because the share is created on that user's behalf and the user must
/// own the resource in the module.
/// </para>
/// <para>
/// The raw token is returned once by the core and only its hash is stored. Viewing a share link
/// never grants capabilities to the anonymous viewer; the module validates the core-signed
/// <c>X-Dnc-Anonymous-Share</c> assertion with the SDK validator and must enforce read-only,
/// resource-scoped access itself.
/// </para>
/// </remarks>
public interface IModuleShareLinks : ICapabilityInterface
{
}
