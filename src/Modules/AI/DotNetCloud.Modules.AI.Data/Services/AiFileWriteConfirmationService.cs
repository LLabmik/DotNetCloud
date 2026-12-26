using DotNetCloud.Core;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Errors;
using DotNetCloud.Core.Modules;
using DotNetCloud.Modules.AI.Data.Services.Tools;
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
/// Persistent, tool-call-bound confirmation gate for AI file writes. A proposal stores the exact
/// resolved payload; only an explicit user confirmation on the same conversation executes it, once.
/// </summary>
public sealed class AiFileWriteConfirmationService : IAiFileWriteConfirmationService
{
    private static readonly TimeSpan ConfirmationLifetime = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan ExecutionTimeout = TimeSpan.FromSeconds(60);

    private const int MaxToolCallIdLength = 128;
    private const int MaxStoredToolCallIdLength = 200;
    private const int MaxFileNameLength = 255;
    private const int MaxContentTypeLength = 128;

    private readonly AiDbContext _db;
    private readonly AiFileWriteService _writes;
    private readonly IAuditLogger _auditLogger;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AiFileWriteConfirmationService> _logger;

    /// <summary>Initializes a new <see cref="AiFileWriteConfirmationService"/>.</summary>
    public AiFileWriteConfirmationService(
        AiDbContext db,
        AiFileWriteService writes,
        IAuditLogger auditLogger,
        ILogger<AiFileWriteConfirmationService> logger,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(writes);
        ArgumentNullException.ThrowIfNull(auditLogger);
        ArgumentNullException.ThrowIfNull(logger);

        _db = db;
        _writes = writes;
        _auditLogger = auditLogger;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async Task<AiFileWriteConfirmationProposal> ProposeAsync(
        Guid conversationId,
        Guid userId,
        string toolCallId,
        AiFileWriteProposal proposal,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        ArgumentException.ThrowIfNullOrWhiteSpace(toolCallId);

        if (!AiFileWriteActions.IsValid(proposal.Action))
        {
            throw new ArgumentException("Unsupported file write action.", nameof(proposal));
        }

        toolCallId = toolCallId.Trim();
        if (toolCallId.Length > MaxToolCallIdLength)
        {
            throw new ArgumentException(
                $"The tool-call id must not exceed {MaxToolCallIdLength} characters.",
                nameof(toolCallId));
        }

        // Only an undecided proposal may be reused. Local models reuse short ids such as
        // "call_0" across turns, so a decided row is history — retire its key before the new
        // proposal claims the same tool-call id.
        var existing = await _db.FileWriteConfirmations
            .FirstOrDefaultAsync(
                c => c.ConversationId == conversationId
                     && c.ToolCallId == toolCallId
                     && c.Status == FileWriteConfirmationStatus.Pending,
                cancellationToken);

        if (existing is not null)
        {
            return new AiFileWriteConfirmationProposal(
                existing.Id,
                existing.ToolCallId,
                existing.Action,
                existing.FileName,
                existing.Summary);
        }

        var decided = await _db.FileWriteConfirmations
            .FirstOrDefaultAsync(
                c => c.ConversationId == conversationId && c.ToolCallId == toolCallId,
                cancellationToken);

        if (decided is not null)
        {
            decided.ToolCallId = RetireToolCallId(toolCallId, decided.Id);
            await _db.SaveChangesAsync(cancellationToken);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var boundedSummary = string.IsNullOrWhiteSpace(proposal.Summary)
            ? proposal.Action
            : proposal.Summary.Trim();
        if (boundedSummary.Length > 500)
        {
            boundedSummary = boundedSummary[..500];
        }

        var fileName = proposal.FileName.Length <= MaxFileNameLength
            ? proposal.FileName
            : proposal.FileName[..MaxFileNameLength];
        var contentType = proposal.ContentType.Length <= MaxContentTypeLength
            ? proposal.ContentType
            : proposal.ContentType[..MaxContentTypeLength];

        var confirmation = new FileWriteConfirmation
        {
            Id = Guid.CreateVersion7(),
            ConversationId = conversationId,
            ToolCallId = toolCallId,
            RequestedByUserId = userId,
            Action = proposal.Action,
            ParentId = proposal.ParentId,
            NodeId = proposal.NodeId,
            FileName = fileName,
            ContentType = contentType,
            Payload = proposal.Payload,
            PayloadHash = AiFileWriteService.ComputePayloadHash(proposal.Payload),
            PayloadBytes = System.Text.Encoding.UTF8.GetByteCount(proposal.Payload),
            Summary = boundedSummary,
            Status = FileWriteConfirmationStatus.Pending,
            CreatedAt = now,
            ExpiresAt = now.Add(ConfirmationLifetime)
        };

        _db.FileWriteConfirmations.Add(confirmation);
        await _db.SaveChangesAsync(cancellationToken);

        return new AiFileWriteConfirmationProposal(
            confirmation.Id,
            confirmation.ToolCallId,
            confirmation.Action,
            confirmation.FileName,
            confirmation.Summary);
    }

    private static string RetireToolCallId(string toolCallId, Guid confirmationId)
    {
        var suffix = $"#{confirmationId:N}";
        var keep = Math.Max(1, MaxStoredToolCallIdLength - suffix.Length);
        var prefix = toolCallId.Length > keep ? toolCallId[..keep] : toolCallId;
        return prefix + suffix;
    }

    /// <inheritdoc />
    public async Task<AiFileWriteConfirmationResult> ConfirmAsync(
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
            return new AiFileWriteConfirmationResult(false, "not_found", null, null, "The confirmation was not found.");
        }

        var confirmation = await _db.FileWriteConfirmations
            .FirstOrDefaultAsync(
                c => c.ConversationId == conversationId && c.ToolCallId == toolCallId,
                cancellationToken);
        if (confirmation is null)
        {
            return new AiFileWriteConfirmationResult(false, "not_found", null, null, "The confirmation was not found.");
        }

        if (confirmation.RequestedByUserId != caller.UserId)
        {
            await _writes.AuditAsync(caller, conversationId, toolCallId, confirmation.Action, confirmation.Id, 0,
                succeeded: false, "proposal belongs to another user", cancellationToken);
            return new AiFileWriteConfirmationResult(false, "forbidden", null, null, "This confirmation is not yours.");
        }

        if (!string.Equals(confirmation.Status, FileWriteConfirmationStatus.Pending, StringComparison.Ordinal))
        {
            return new AiFileWriteConfirmationResult(
                false,
                confirmation.Status,
                confirmation.ResultNodeId?.ToString("D"),
                null,
                "This confirmation has already been decided.");
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        if (confirmation.ExpiresAt <= now)
        {
            confirmation.Status = FileWriteConfirmationStatus.Expired;
            confirmation.DecidedAt = now;
            confirmation.OutcomeStatus = "Expired";
            if (!await TryTransitionAsync(confirmation, cancellationToken))
            {
                return new AiFileWriteConfirmationResult(
                    false,
                    FileWriteConfirmationStatus.Expired,
                    null,
                    null,
                    "This confirmation has already been decided.");
            }

            await _writes.AuditAsync(caller, conversationId, toolCallId, confirmation.Action, confirmation.Id, 0,
                succeeded: false, "proposal expired", cancellationToken);
            return new AiFileWriteConfirmationResult(false, "expired", null, null, "This confirmation has expired.");
        }

        // The executed payload is the one stored in the proposal, never a re-interpretation of the
        // model's arguments. Verify its hash before claiming the row.
        if (!string.Equals(
                AiFileWriteService.ComputePayloadHash(confirmation.Payload),
                confirmation.PayloadHash,
                StringComparison.Ordinal))
        {
            confirmation.Status = FileWriteConfirmationStatus.Confirmed;
            confirmation.DecidedByUserId = caller.UserId;
            confirmation.DecidedAt = now;
            confirmation.OutcomeStatus = "Failed";
            confirmation.OutcomeError = "The stored proposal failed its integrity check.";
            await PersistOutcomeAsync(
                conversationId,
                toolCallId,
                "The proposed file write was refused because its stored content did not match its recorded hash.");

            await _writes.AuditAsync(caller, conversationId, toolCallId, confirmation.Action, confirmation.Id,
                confirmation.PayloadBytes, succeeded: false, "payload hash mismatch", cancellationToken);
            return new AiFileWriteConfirmationResult(
                false,
                "failed",
                null,
                null,
                "The proposed file write failed its integrity check.");
        }

        // Claim the proposal before executing it. Status is a concurrency token, so this save
        // only succeeds while the row is still pending: concurrent confirms and a concurrent
        // decline lose the race and never write twice.
        confirmation.Status = FileWriteConfirmationStatus.Running;
        confirmation.DecidedByUserId = caller.UserId;
        confirmation.DecidedAt = now;
        if (!await TryTransitionAsync(confirmation, cancellationToken))
        {
            return new AiFileWriteConfirmationResult(
                false,
                confirmation.Status,
                null,
                null,
                "This confirmation has already been decided.");
        }

        var proposal = new AiFileWriteProposal
        {
            Action = confirmation.Action,
            ParentId = confirmation.ParentId,
            NodeId = confirmation.NodeId,
            FileName = confirmation.FileName,
            ContentType = confirmation.ContentType,
            Payload = confirmation.Payload,
            Summary = confirmation.Summary
        };

        AiFileWriteResult? written = null;
        string? failureMessage = null;
        var requiredScopes = new List<string>();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ExecutionTimeout);
        try
        {
            written = await _writes.ExecuteAsync(proposal, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            failureMessage = $"The write did not complete within {ExecutionTimeout.TotalSeconds:0} seconds.";
        }
        catch (RpcException ex)
        {
            failureMessage = TranslateRpcFailure(ex);
            if (IsConsentRequired(ex))
            {
                requiredScopes.Add(ModuleScopes.FilesWrite);
            }
        }
        catch (DncModuleApiException ex)
        {
            failureMessage = TranslateApiFailure(ex);
            if (string.Equals(ex.Code, ErrorCodes.ModuleConsentRequired, StringComparison.Ordinal))
            {
                requiredScopes.Add(ModuleScopes.FilesWrite);
            }
        }
        catch (AiFileWriteValidationException ex)
        {
            failureMessage = ex.Message;
        }
        catch (OperationCanceledException)
        {
            // The caller went away while the upload was in flight. It may or may not have run, so
            // leave the proposal in a terminal state that can never be claimed again.
            confirmation.Status = FileWriteConfirmationStatus.Confirmed;
            confirmation.DecidedAt = _timeProvider.GetUtcNow().UtcDateTime;
            confirmation.OutcomeStatus = "Cancelled";
            confirmation.OutcomeError = "The request was cancelled before the outcome was known.";
            await PersistOutcomeAsync(
                conversationId,
                toolCallId,
                "The file write was interrupted; its outcome is unknown.");
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "Confirmed file write {Action} failed with {ExceptionType}",
                confirmation.Action,
                ex.GetType().Name);
            failureMessage = "The file write could not be completed.";
        }

        confirmation.Status = FileWriteConfirmationStatus.Confirmed;
        confirmation.DecidedByUserId = caller.UserId;
        confirmation.DecidedAt = _timeProvider.GetUtcNow().UtcDateTime;
        confirmation.OutcomeStatus = written is not null ? "Succeeded" : "Failed";
        confirmation.OutcomeError = written is not null ? null : failureMessage;
        confirmation.ResultNodeId = written?.NodeId;

        var output = written is not null
            ? $"Wrote {written.Name} ({written.Size.ToString(System.Globalization.CultureInfo.InvariantCulture)} bytes)."
            : failureMessage ?? "The file write failed.";
        await PersistOutcomeAsync(conversationId, toolCallId, output);

        await _writes.AuditAsync(
            caller,
            conversationId,
            toolCallId,
            confirmation.Action,
            written?.NodeId ?? confirmation.Id,
            written?.BytesUploaded ?? confirmation.PayloadBytes,
            succeeded: written is not null,
            written is null ? failureMessage : null,
            cancellationToken);

        return written is not null
            ? new AiFileWriteConfirmationResult(true, "confirmed", written.NodeId.ToString("D"), output, null)
            : new AiFileWriteConfirmationResult(
                false,
                "failed",
                null,
                null,
                failureMessage,
                requiredScopes.Count > 0 ? requiredScopes : null);
    }

    /// <inheritdoc />
    public async Task<AiFileWriteConfirmationResult> DeclineAsync(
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
            return new AiFileWriteConfirmationResult(false, "not_found", null, null, "The confirmation was not found.");
        }

        var confirmation = await _db.FileWriteConfirmations
            .FirstOrDefaultAsync(
                c => c.ConversationId == conversationId && c.ToolCallId == toolCallId,
                cancellationToken);
        if (confirmation is null)
        {
            return new AiFileWriteConfirmationResult(false, "not_found", null, null, "The confirmation was not found.");
        }

        if (confirmation.RequestedByUserId != caller.UserId)
        {
            await _writes.AuditAsync(caller, conversationId, toolCallId, confirmation.Action, confirmation.Id, 0,
                succeeded: false, "proposal belongs to another user", cancellationToken);
            return new AiFileWriteConfirmationResult(false, "forbidden", null, null, "This confirmation is not yours.");
        }

        if (!string.Equals(confirmation.Status, FileWriteConfirmationStatus.Pending, StringComparison.Ordinal))
        {
            return new AiFileWriteConfirmationResult(
                false,
                confirmation.Status,
                null,
                null,
                "This confirmation has already been decided.");
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        confirmation.Status = FileWriteConfirmationStatus.Declined;
        confirmation.DecidedByUserId = caller.UserId;
        confirmation.DecidedAt = now;
        confirmation.OutcomeStatus = "Declined";

        if (!await TryTransitionAsync(confirmation, cancellationToken))
        {
            return new AiFileWriteConfirmationResult(
                false,
                confirmation.Status,
                null,
                null,
                "This confirmation has already been decided.");
        }

        await PersistOutcomeAsync(
            conversationId,
            toolCallId,
            "The user declined this file write. Nothing was written.");

        await _writes.AuditAsync(caller, conversationId, toolCallId, confirmation.Action, confirmation.Id, 0,
            succeeded: false, "declined", cancellationToken);

        return new AiFileWriteConfirmationResult(true, "declined", null, null, null);
    }

    /// <inheritdoc />
    public async Task<int> ExpirePendingAsync(
        Guid conversationId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var pending = await _db.FileWriteConfirmations
            .Where(c => c.ConversationId == conversationId
                        && c.Status == FileWriteConfirmationStatus.Pending)
            .ToListAsync(cancellationToken);
        if (pending.Count == 0)
        {
            return 0;
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        foreach (var confirmation in pending)
        {
            confirmation.Status = FileWriteConfirmationStatus.Expired;
            confirmation.DecidedAt = now;
            confirmation.OutcomeStatus = string.IsNullOrWhiteSpace(reason) ? "Expired" : reason;
        }

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            return pending.Count;
        }
        catch (DbUpdateConcurrencyException)
        {
            // A concurrent confirm/decline already transitioned a row; the status check in
            // ConfirmAsync is the authoritative gate, so a lost expiry race is harmless.
            _db.ChangeTracker.Clear();
            return 0;
        }
    }

    /// <summary>
    /// Saves a status transition guarded by the <c>Status</c> concurrency token. Returns
    /// <see langword="false"/> and reloads the row when another decision won the race.
    /// </summary>
    private async Task<bool> TryTransitionAsync(
        FileWriteConfirmation confirmation,
        CancellationToken cancellationToken)
    {
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            await _db.Entry(confirmation).ReloadAsync(cancellationToken);
            return false;
        }
    }

    /// <summary>
    /// Records the terminal outcome and the tool-result text. Runs with
    /// <see cref="CancellationToken.None"/> so a client disconnect cannot leave the claimed
    /// proposal without an outcome.
    /// </summary>
    private async Task PersistOutcomeAsync(
        Guid conversationId,
        string toolCallId,
        string toolResultContent)
    {
        var resultMessage = await _db.ConversationMessages
            .AsTracking()
            .FirstOrDefaultAsync(
                m => m.ConversationId == conversationId
                     && m.ToolCallId == toolCallId
                     && m.Role == "tool",
                CancellationToken.None);

        if (resultMessage is not null)
        {
            resultMessage.Content = toolResultContent;
            resultMessage.TokenCount = AiTokenEstimator.EstimateTokens(toolResultContent);
        }

        await _db.SaveChangesAsync(CancellationToken.None);
    }

    private static bool IsConsentRequired(RpcException ex)
        => string.Equals(ex.Trailers?.GetValue("error-code"), ErrorCodes.ModuleConsentRequired, StringComparison.Ordinal)
            || (ex.Status.Detail?.Contains(ErrorCodes.ModuleConsentRequired, StringComparison.Ordinal) ?? false);

    private static string TranslateRpcFailure(RpcException ex)
    {
        var code = ex.Trailers?.GetValue("error-code");
        if (IsConsentRequired(ex))
        {
            return AiFileWriteDefaults.ConsentRequiredMessage;
        }

        if (string.Equals(code, "CAP_NOT_GRANTED", StringComparison.Ordinal)
            || string.Equals(code, "CAP_FORBIDDEN", StringComparison.Ordinal)
            || (ex.Status.Detail?.Contains("CAP_NOT_GRANTED", StringComparison.Ordinal) ?? false))
        {
            return AiFileWriteDefaults.CapabilityNotGrantedMessage;
        }

        if (ex.StatusCode == StatusCode.FailedPrecondition
            && (ex.Status.Detail?.Contains("FILE_READ_ONLY", StringComparison.Ordinal) ?? false))
        {
            return AiFileWriteDefaults.FileReadOnlyMessage;
        }

        return ex.StatusCode switch
        {
            StatusCode.NotFound or StatusCode.PermissionDenied => AiFileWriteDefaults.FileNotAccessibleMessage,
            StatusCode.InvalidArgument => "The Files module rejected the file name or content.",
            StatusCode.ResourceExhausted => "The file is too large to write.",
            _ => "The file write could not be completed."
        };
    }

    private static string TranslateApiFailure(DncModuleApiException ex)
    {
        if (string.Equals(ex.Code, ErrorCodes.ModuleConsentRequired, StringComparison.Ordinal))
        {
            return AiFileWriteDefaults.ConsentRequiredMessage;
        }

        if (string.Equals(ex.Code, ErrorCodes.CapabilityNotGranted, StringComparison.Ordinal)
            || string.Equals(ex.Code, "CAP_FORBIDDEN", StringComparison.Ordinal))
        {
            return AiFileWriteDefaults.CapabilityNotGrantedMessage;
        }

        return ex.StatusCode is 403 or 404
            ? AiFileWriteDefaults.FileNotAccessibleMessage
            : "The file write could not be completed.";
    }
}
