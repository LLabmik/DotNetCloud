using DotNetCloud.Core.Admin;

namespace DotNetCloud.Admin.Operations;

/// <summary>
/// Executes one allowlisted administration operation. The caller (the core's
/// <c>ExecuteAdminOperation</c> handler) is responsible for the capability grant, the
/// administrator role check, the timeout and the audit entry.
/// </summary>
public interface IAdminOperationsService
{
    /// <summary>
    /// Validates and executes one operation. Never throws for an invalid or refused request: the
    /// refusal is returned as a failed <see cref="AdminOperationResult"/>.
    /// </summary>
    /// <param name="invocation">The requested operation and its arguments.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The capped, scrubbed outcome.</returns>
    Task<AdminOperationResult> ExecuteAsync(
        AdminOperationInvocation invocation,
        CancellationToken cancellationToken = default);
}
