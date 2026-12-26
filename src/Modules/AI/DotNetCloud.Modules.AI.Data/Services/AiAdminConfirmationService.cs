using DotNetCloud.Core;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Modules.AI.Models;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Api;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using IAuditLogger = DotNetCloud.Core.Capabilities.IAuditLogger;
using AuditEntry = DotNetCloud.Core.Capabilities.AuditEntry;
using AuditAction = DotNetCloud.Core.Capabilities.AuditAction;

namespace DotNetCloud.Modules.AI.Data.Services;

/// <summary>
/// Persistent, tool-call-bound confirmation gate for mutating administration operations.
/// </summary>
public sealed class AiAdminConfirmationService : IAiAdminConfirmationService
{
    private static readonly TimeSpan ConfirmationLifetime = TimeSpan.FromMinutes(15);
    private readonly AiDbContext _db;
    private readonly IDncModuleApi _moduleApi;
    private readonly IAuditLogger _auditLogger;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AiAdminConfirmationService> _logger;

    /// <summary>Initializes a new <see cref="AiAdminConfirmationService"/>.</summary>
    /// <param name="db">AI module database.</param>
    /// <param name="moduleApi">Core module API.</param>
    /// <param name="auditLogger">Audit logger.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="timeProvider">Clock.</param>
    public AiAdminConfirmationService(
        AiDbContext db,
        IDncModuleApi moduleApi,
        IAuditLogger auditLogger,
        ILogger<AiAdminConfirmationService> logger,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(moduleApi);
        ArgumentNullException.ThrowIfNull(auditLogger);
        ArgumentNullException.ThrowIfNull(logger);

        _db = db;
        _moduleApi = moduleApi;
        _auditLogger = auditLogger;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async Task<AiAdminConfirmationProposal> ProposeAsync(
        Guid conversationId,
        Guid userId,
        string toolCallId,
        AdminOperationRequest request,
        string summary,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(toolCallId);

        var existing = await _db.AdminOperationConfirmations
            .FirstOrDefaultAsync(
                c => c.ConversationId == conversationId && c.ToolCallId == toolCallId,
                cancellationToken);

        if (existing is not null)
        {
            return new AiAdminConfirmationProposal(
                existing.Id,
                existing.ToolCallId,
                existing.Operation,
                existing.Summary);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var boundedSummary = string.IsNullOrWhiteSpace(summary)
            ? request.Operation
            : summary.Trim();
        if (boundedSummary.Length > 500)
        {
            boundedSummary = boundedSummary[..500];
        }

        var confirmation = new AdminOperationConfirmation
        {
            Id = Guid.CreateVersion7(),
            ConversationId = conversationId,
            ToolCallId = toolCallId,
            RequestedByUserId = userId,
            Operation = request.Operation,
            ModuleId = request.ModuleId,
            Lines = request.Lines,
            Level = request.Level,
            Summary = boundedSummary,
            Status = AdminOperationConfirmationStatus.Pending,
            CreatedAt = now,
            ExpiresAt = now.Add(ConfirmationLifetime)
        };

        _db.AdminOperationConfirmations.Add(confirmation);
        await _db.SaveChangesAsync(cancellationToken);

        return new AiAdminConfirmationProposal(
            confirmation.Id,
            confirmation.ToolCallId,
            confirmation.Operation,
            confirmation.Summary);
    }

    /// <inheritdoc />
    public async Task<AiAdminConfirmationResult> ConfirmAsync(
        CallerContext caller,
        Guid conversationId,
        string toolCallId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentException.ThrowIfNullOrWhiteSpace(toolCallId);

        var conversation = await _db.Conversations
            .FirstOrDefaultAsync(
                c => c.Id == conversationId && c.OwnerId == caller.UserId,
                cancellationToken);
        if (conversation is null)
        {
            await AuditDecisionAsync(caller, conversationId, toolCallId, null, null, "not_found", null,
                AuditAction.AdminOperationDenied, cancellationToken);
            return new AiAdminConfirmationResult(false, "not_found", null, "The confirmation was not found.");
        }

        var confirmation = await _db.AdminOperationConfirmations
            .FirstOrDefaultAsync(
                c => c.ConversationId == conversationId && c.ToolCallId == toolCallId,
                cancellationToken);
        if (confirmation is null)
        {
            await AuditDecisionAsync(caller, conversationId, toolCallId, null, null, "not_found", null,
                AuditAction.AdminOperationDenied, cancellationToken);
            return new AiAdminConfirmationResult(false, "not_found", null, "The confirmation was not found.");
        }

        if (confirmation.RequestedByUserId != caller.UserId)
        {
            await AuditDecisionAsync(caller, conversationId, toolCallId, confirmation.Operation, confirmation.ModuleId,
                "forbidden", "proposal belongs to another user", AuditAction.AdminOperationDenied, cancellationToken);
            return new AiAdminConfirmationResult(false, "forbidden", null, "This confirmation is not yours.");
        }

        if (!string.Equals(confirmation.Status, AdminOperationConfirmationStatus.Pending, StringComparison.Ordinal))
        {
            return new AiAdminConfirmationResult(
                false,
                confirmation.Status,
                null,
                "This confirmation has already been decided.");
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        if (confirmation.ExpiresAt <= now)
        {
            confirmation.Status = AdminOperationConfirmationStatus.Expired;
            confirmation.DecidedAt = now;
            await _db.SaveChangesAsync(cancellationToken);
            await AuditDecisionAsync(caller, conversationId, toolCallId, confirmation.Operation, confirmation.ModuleId,
                "expired", "proposal expired", AuditAction.AdminOperationDenied, cancellationToken);
            return new AiAdminConfirmationResult(false, "expired", null, "This confirmation has expired.");
        }

        var request = new DncAdminOperationRequest(
            confirmation.Operation,
            confirmation.ModuleId,
            confirmation.Lines,
            confirmation.Level,
            conversationId.ToString());

        DncAdminOperationResult operationResult;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(AdminOperationLimits.Timeout);
        try
        {
            operationResult = await _moduleApi.ExecuteAdminOperationAsync(request, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            operationResult = new DncAdminOperationResult(
                false,
                "Failed",
                null,
                $"The operation did not complete within {AdminOperationLimits.Timeout.TotalSeconds:0} seconds.");
        }
        catch (DncModuleApiException ex)
        {
            operationResult = TranslateApiFailure(ex);
        }
        catch (RpcException ex)
        {
            operationResult = TranslateRpcFailure(ex);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "Confirmed administration operation {Operation} failed with {ExceptionType}",
                confirmation.Operation,
                ex.GetType().Name);
            operationResult = new DncAdminOperationResult(
                false,
                "Failed",
                null,
                "The administration operation failed.");
        }

        confirmation.Status = AdminOperationConfirmationStatus.Confirmed;
        confirmation.DecidedByUserId = caller.UserId;
        confirmation.DecidedAt = _timeProvider.GetUtcNow().UtcDateTime;
        confirmation.OutcomeStatus = operationResult.Status;
        confirmation.OutcomeError = operationResult.Succeeded ? null : operationResult.ErrorMessage;

        await UpdateToolResultMessageAsync(
            conversationId,
            toolCallId,
            operationResult.Succeeded
                ? operationResult.Output ?? "The administration operation completed."
                : operationResult.ErrorMessage ?? "The administration operation failed.",
            cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);

        await AuditDecisionAsync(
            caller,
            conversationId,
            toolCallId,
            confirmation.Operation,
            confirmation.ModuleId,
            operationResult.Status,
            operationResult.ErrorMessage,
            operationResult.Succeeded ? AuditAction.AdminOperationExecuted : AuditAction.AdminOperationDenied,
            cancellationToken);

        return new AiAdminConfirmationResult(
            operationResult.Succeeded,
            operationResult.Succeeded ? "confirmed" : "failed",
            operationResult.Output,
            operationResult.ErrorMessage);
    }

    /// <inheritdoc />
    public async Task<AiAdminConfirmationResult> DeclineAsync(
        CallerContext caller,
        Guid conversationId,
        string toolCallId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentException.ThrowIfNullOrWhiteSpace(toolCallId);

        var conversation = await _db.Conversations
            .FirstOrDefaultAsync(
                c => c.Id == conversationId && c.OwnerId == caller.UserId,
                cancellationToken);
        if (conversation is null)
        {
            return new AiAdminConfirmationResult(false, "not_found", null, "The confirmation was not found.");
        }

        var confirmation = await _db.AdminOperationConfirmations
            .FirstOrDefaultAsync(
                c => c.ConversationId == conversationId && c.ToolCallId == toolCallId,
                cancellationToken);
        if (confirmation is null)
        {
            return new AiAdminConfirmationResult(false, "not_found", null, "The confirmation was not found.");
        }

        if (confirmation.RequestedByUserId != caller.UserId)
        {
            await AuditDecisionAsync(caller, conversationId, toolCallId, confirmation.Operation, confirmation.ModuleId,
                "forbidden", "proposal belongs to another user", AuditAction.AdminOperationDenied, cancellationToken);
            return new AiAdminConfirmationResult(false, "forbidden", null, "This confirmation is not yours.");
        }

        if (!string.Equals(confirmation.Status, AdminOperationConfirmationStatus.Pending, StringComparison.Ordinal))
        {
            return new AiAdminConfirmationResult(
                false,
                confirmation.Status,
                null,
                "This confirmation has already been decided.");
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        confirmation.Status = AdminOperationConfirmationStatus.Declined;
        confirmation.DecidedByUserId = caller.UserId;
        confirmation.DecidedAt = now;
        confirmation.OutcomeStatus = "Declined";

        await UpdateToolResultMessageAsync(
            conversationId,
            toolCallId,
            "The user declined this administration operation. Nothing was executed.",
            cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);

        await AuditDecisionAsync(caller, conversationId, toolCallId, confirmation.Operation, confirmation.ModuleId,
            "declined", null, AuditAction.AdminOperationDenied, cancellationToken);

        return new AiAdminConfirmationResult(true, "declined", null, null);
    }

    private async Task UpdateToolResultMessageAsync(
        Guid conversationId,
        string toolCallId,
        string content,
        CancellationToken cancellationToken)
    {
        var resultMessage = await _db.ConversationMessages
            .AsTracking()
            .FirstOrDefaultAsync(
                m => m.ConversationId == conversationId
                     && m.ToolCallId == toolCallId
                     && m.Role == "tool",
                cancellationToken);

        if (resultMessage is null)
        {
            return;
        }

        resultMessage.Content = content;
        resultMessage.TokenCount = AiTokenEstimator.EstimateTokens(content);
    }

    private async Task AuditDecisionAsync(
        CallerContext caller,
        Guid conversationId,
        string toolCallId,
        string? operation,
        string? moduleId,
        string outcome,
        string? detail,
        AuditAction action,
        CancellationToken cancellationToken)
    {
        try
        {
            var safeOperation = string.IsNullOrWhiteSpace(operation)
                ? "unknown"
                : LogSanitizer.Sanitize(operation);
            var safeModule = string.IsNullOrWhiteSpace(moduleId)
                ? "-"
                : LogSanitizer.Sanitize(moduleId);
            var safeToolCall = LogSanitizer.Sanitize(toolCallId);
            var safeDetail = string.IsNullOrWhiteSpace(detail)
                ? string.Empty
                : $"; detail={LogSanitizer.Sanitize(detail)}";

            await _auditLogger.LogAsync(new AuditEntry
            {
                Caller = caller,
                ModuleId = "dotnetcloud.ai",
                Action = action,
                EntityType = "AdminOperation",
                EntityId = conversationId,
                Description =
                    $"toolCall={safeToolCall}; operation={safeOperation}; module={safeModule}; " +
                    $"outcome={outcome}{safeDetail}"
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                "AI administration confirmation audit failed with {ExceptionType}",
                ex.GetType().Name);
        }
    }

    private static DncAdminOperationResult TranslateApiFailure(DncModuleApiException ex)
    {
        if (string.Equals(ex.Code, "CAP_NOT_GRANTED", StringComparison.Ordinal)
            || string.Equals(ex.Code, "CAP_FORBIDDEN", StringComparison.Ordinal))
        {
            return new DncAdminOperationResult(
                false,
                "Forbidden",
                null,
                "The assistant has not been granted the IAdminOperations capability.");
        }

        if (string.Equals(ex.Code, "PERMISSION_DENIED", StringComparison.Ordinal)
            || string.Equals(ex.Code, "AUTH_REQUIRED", StringComparison.Ordinal))
        {
            return new DncAdminOperationResult(false, "Forbidden", null, "Administrator role is required.");
        }

        return new DncAdminOperationResult(
            false,
            "Failed",
            null,
            "The administration operation could not be completed.");
    }

    private static DncAdminOperationResult TranslateRpcFailure(RpcException ex) =>
        ex.StatusCode switch
        {
            StatusCode.PermissionDenied => new DncAdminOperationResult(
                false, "Forbidden", null, "Administrator role is required."),
            StatusCode.Unauthenticated => new DncAdminOperationResult(
                false, "Forbidden", null, "Administrator role is required."),
            _ => new DncAdminOperationResult(
                false, "Failed", null, "The administration operation could not be completed.")
        };
}
