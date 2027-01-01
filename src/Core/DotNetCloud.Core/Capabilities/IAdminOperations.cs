namespace DotNetCloud.Core.Capabilities;

/// <summary>
/// Executes allowlisted DotNetCloud administration operations on behalf of an administrator.
/// </summary>
/// <remarks>
/// <para>
/// Privileged capability: the module needs an explicit grant, and every call additionally requires
/// the acting user to hold the Administrator role in the core. There is no per-user consent scope —
/// the administrator's request is the consent, and a mutating operation is only executed after the
/// administrator confirms the exact proposal shown to them.
/// </para>
/// <para>
/// The allowlist (see <c>AdminOperationCatalog</c> in <c>DotNetCloud.Admin.Operations</c>) is closed:
/// a module cannot name an arbitrary CLI command, shell command or file path. Every call, including
/// refusals, is written to the core audit log.
/// </para>
/// </remarks>
public interface IAdminOperations : ICapabilityInterface
{
}
