using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Modules.AI.Models;
using DotNetCloud.Modules.AI.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using AuditAction = DotNetCloud.Core.Capabilities.AuditAction;
using AuditEntry = DotNetCloud.Core.Capabilities.AuditEntry;
using IAuditLogger = DotNetCloud.Core.Capabilities.IAuditLogger;

namespace DotNetCloud.Modules.AI.Data.Services;

/// <summary>
/// Implements the AI context budget, the four compaction trigger points, the rolling summary and
/// watermark, and the code-assembled session-state block.
/// </summary>
public sealed class AiContextManager : IAiContextManager
{
    internal const int SummaryMaxTokens = 1_000;

    private const int BackgroundCompactionTimeoutSeconds = 60;
    private const string BackgroundCompactionFailedLog = "Background compaction failed for conversation {ConversationId}";

    private const string SummaryPrompt = """
        You maintain a compact record of a conversation so it can continue without the full history.
        Keep: the user's goal, decisions made, files and identifiers touched, what was tried and failed, pending steps.
        Drop: pleasantries, restated tool output, reasoning. Do not add anything that is not in the transcript.
        Output plain bullet points under: Goal / State / Decisions / Files and IDs / Open items. Max 250 words.
        """;

    private readonly AiDbContext _db;
    private readonly IOllamaClient _ollamaClient;
    private readonly IAiCompletionQueue _queue;
    private readonly IAiSettingsProvider _settingsProvider;
    private readonly IAuditLogger _auditLogger;
    private readonly AiCompactionTracker _compactionTracker;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<AiContextManager> _logger;

    /// <summary>Initializes a new instance of the <see cref="AiContextManager"/> class.</summary>
    public AiContextManager(
        AiDbContext db,
        IOllamaClient ollamaClient,
        IAiCompletionQueue queue,
        IAiSettingsProvider settingsProvider,
        IAuditLogger auditLogger,
        AiCompactionTracker compactionTracker,
        IServiceScopeFactory scopeFactory,
        ILogger<AiContextManager> logger)
    {
        _db = db;
        _ollamaClient = ollamaClient;
        _queue = queue;
        _settingsProvider = settingsProvider;
        _auditLogger = auditLogger;
        _compactionTracker = compactionTracker;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    /// <inheritdoc />
    public AiCompactionState GetCompactionState(Guid conversationId)
        => _compactionTracker.GetState(conversationId);

    /// <inheritdoc />
    public async Task<AiContextUsage> GetUsageAsync(
        Conversation conversation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conversation);

        var settings = await LoadSettingsAsync(cancellationToken);

        // Prefer the measured value: the conversation-level baseline first, then the most recent
        // assistant message's persisted PromptTokens. After a compaction reset the last assistant
        // message's PromptTokens is stale (it measured the pre-compaction prompt), so fall back to
        // an estimate of the compacted context (summary + active messages) instead.
        var lastAssistant = conversation.ContextTokens is null
            ? conversation.Messages
                .Where(m => string.Equals(m.Role, "assistant", StringComparison.OrdinalIgnoreCase) && m.PromptTokens.HasValue)
                .OrderBy(m => m.CreatedAt)
                .LastOrDefault()
            : null;

        var measurementIsFresh = lastAssistant is not null
            && (!conversation.SummaryUpdatedAt.HasValue || lastAssistant.CreatedAt > conversation.SummaryUpdatedAt.Value);

        var measured = conversation.ContextTokens
            ?? (measurementIsFresh ? lastAssistant!.PromptTokens : null);

        var tokens = measured ?? EstimateActiveContextTokens(conversation);
        var active = AiContextPromptBuilder.GetActiveMessages(conversation, pendingMessage: null);

        return new AiContextUsage
        {
            ContextTokens = Math.Max(0, tokens),
            ContextWindowTokens = settings.ContextWindowTokens,
            HighWaterTokens = settings.HighWaterTokens,
            CompactionState = _compactionTracker.GetState(conversation.Id),
            SummaryThroughMessageId = conversation.SummaryThroughMessageId,
            CanCompact = active.Count > 1
        };
    }

    /// <inheritdoc />
    public async Task<AiCompactionRequestResult> RequestManualCompactionAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default)
    {
        var conversation = await _db.Conversations
            .Include(c => c.Messages.OrderBy(m => m.CreatedAt))
            .FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken);

        if (conversation is null)
        {
            return new AiCompactionRequestResult { Outcome = AiCompactionRequestOutcome.NotFound };
        }

        var active = AiContextPromptBuilder.GetActiveMessages(conversation, pendingMessage: null);
        if (active.Count <= 1)
        {
            return new AiCompactionRequestResult { Outcome = AiCompactionRequestOutcome.NothingToCompact };
        }

        if (!_compactionTracker.TryBeginQueued(conversationId))
        {
            return new AiCompactionRequestResult { Outcome = AiCompactionRequestOutcome.AlreadyBusy };
        }

        try
        {
            var handle = _queue.EnqueueBackground(
                queueToken => RunBackgroundCompactionAsync(conversationId, AiCompactionTrigger.Manual, queueToken),
                CancellationToken.None);

            return new AiCompactionRequestResult
            {
                Outcome = AiCompactionRequestOutcome.Queued,
                QueuedPosition = handle.Position,
                QueueTotal = handle.Total
            };
        }
        catch
        {
            _compactionTracker.MarkIdle(conversationId);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<AiContextFitResult> EnsureFitsAsync(
        Conversation conversation,
        ConversationMessage pendingMessage,
        AiContextCallSite callSite,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        ArgumentNullException.ThrowIfNull(pendingMessage);

        var settings = await LoadSettingsAsync(cancellationToken);
        var projected = ComputeProjectedTokens(conversation, settings, pendingMessage, assistantMessage: null);

        if (projected <= settings.HighWaterTokens)
        {
            return new AiContextFitResult
            {
                Decision = AiContextDecision.Normal,
                ProjectedTokens = projected,
                TokensBefore = projected,
                TokensAfter = projected,
                SummaryThroughMessageId = conversation.SummaryThroughMessageId
            };
        }

        if (callSite == AiContextCallSite.AgentLoopIteration
            && !HasPendingToolCall(conversation)
            && HasGrowthSinceCompaction(conversation, settings, pendingMessage))
        {
            var result = await CompactThroughQueueAsync(
                conversation,
                settings,
                AiCompactionTrigger.AgentLoopIteration,
                cancellationToken);
            return result with { ProjectedTokens = projected };
        }

        return new AiContextFitResult
        {
            Decision = AiContextDecision.Trim,
            ProjectedTokens = projected,
            TokensBefore = projected,
            TokensAfter = projected,
            SummaryThroughMessageId = conversation.SummaryThroughMessageId
        };
    }

    /// <inheritdoc />
    public async Task<AiContextFitResult> OnTurnCompletedAsync(
        Conversation conversation,
        ConversationMessage userMessage,
        ConversationMessage assistantMessage,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        ArgumentNullException.ThrowIfNull(userMessage);
        ArgumentNullException.ThrowIfNull(assistantMessage);

        var settings = await LoadSettingsAsync(cancellationToken);
        var projected = ComputeProjectedTokens(conversation, settings, pendingMessage: null, assistantMessage);

        if (projected <= settings.HighWaterTokens
            || !HasGrowthSinceCompaction(conversation, settings, userMessage, assistantMessage))
        {
            return new AiContextFitResult
            {
                Decision = AiContextDecision.Normal,
                ProjectedTokens = projected,
                TokensBefore = projected,
                TokensAfter = projected,
                SummaryThroughMessageId = conversation.SummaryThroughMessageId
            };
        }

        if (!_compactionTracker.TryBeginQueued(conversation.Id))
        {
            return new AiContextFitResult
            {
                Decision = AiContextDecision.Normal,
                ProjectedTokens = projected,
                TokensBefore = projected,
                TokensAfter = projected,
                SummaryThroughMessageId = conversation.SummaryThroughMessageId
            };
        }

        var conversationId = conversation.Id;
        try
        {
            _ = _queue.EnqueueBackgroundAsync(
                queueToken => RunBackgroundCompactionAsync(conversationId, AiCompactionTrigger.TaskBoundary, queueToken),
                CancellationToken.None);
        }
        catch
        {
            _compactionTracker.MarkIdle(conversationId);
            throw;
        }

        return new AiContextFitResult
        {
            Decision = AiContextDecision.Compact,
            ProjectedTokens = projected,
            TokensBefore = projected,
            TokensAfter = projected,
            QueuedBackgroundCompaction = true,
            SummaryThroughMessageId = conversation.SummaryThroughMessageId
        };
    }

    /// <inheritdoc />
    public async Task<AiContextFitResult> OnTaskCompletedAsync(
        Conversation conversation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conversation);

        var settings = await LoadSettingsAsync(cancellationToken);
        var projected = ComputeProjectedTokens(conversation, settings, pendingMessage: null, assistantMessage: null);

        if (projected <= settings.LowWaterTokens
            || !HasGrowthSinceCompaction(conversation, settings))
        {
            return new AiContextFitResult
            {
                Decision = AiContextDecision.Normal,
                ProjectedTokens = projected,
                TokensBefore = projected,
                TokensAfter = projected,
                SummaryThroughMessageId = conversation.SummaryThroughMessageId
            };
        }

        var result = await CompactThroughQueueAsync(
            conversation,
            settings,
            AiCompactionTrigger.TaskCompletion,
            cancellationToken);
        return result with { ProjectedTokens = projected };
    }

    /// <inheritdoc />
    public async Task<AiContextFitResult> RecoverFromProviderErrorAsync(
        Conversation conversation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conversation);

        var settings = await LoadSettingsAsync(cancellationToken);
        var before = EstimateActiveContextTokens(conversation);
        var result = await HardDropCoreAsync(
            conversation,
            settings,
            AiCompactionTrigger.ProviderErrorFallback,
            "provider-error-fallback",
            before,
            cancellationToken);
        return result with { ProjectedTokens = before };
    }

    /// <inheritdoc />
    public async Task<AiContextFitResult> CompactConversationAsync(
        Guid conversationId,
        AiCompactionTrigger trigger,
        CancellationToken cancellationToken = default)
    {
        var conversation = await _db.Conversations
            .Include(c => c.Messages.OrderBy(m => m.CreatedAt))
            .FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken);

        if (conversation is null)
        {
            return new AiContextFitResult();
        }

        var settings = await LoadSettingsAsync(cancellationToken);
        return await CompactCoreAsync(conversation, settings, trigger, cancellationToken);
    }

    private async Task RunBackgroundCompactionAsync(
        Guid conversationId,
        AiCompactionTrigger trigger,
        CancellationToken queueToken)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(queueToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(BackgroundCompactionTimeoutSeconds));

            _compactionTracker.MarkRunning(conversationId);
            using var scope = _scopeFactory.CreateScope();
            var manager = scope.ServiceProvider.GetRequiredService<IAiContextManager>();
            await manager.CompactConversationAsync(conversationId, trigger, timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Background compaction cancelled or timed out for conversation {ConversationId}", conversationId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, BackgroundCompactionFailedLog, conversationId);
        }
        finally
        {
            _compactionTracker.MarkIdle(conversationId);
        }
    }

    private async Task<AiContextFitResult> CompactThroughQueueAsync(
        Conversation conversation,
        ContextSettings settings,
        AiCompactionTrigger trigger,
        CancellationToken cancellationToken)
    {
        if (!_compactionTracker.TryBeginQueued(conversation.Id))
        {
            var current = EstimateActiveContextTokens(conversation);
            return new AiContextFitResult
            {
                Decision = AiContextDecision.Normal,
                TokensBefore = current,
                TokensAfter = current,
                SummaryThroughMessageId = conversation.SummaryThroughMessageId
            };
        }

        try
        {
            _compactionTracker.MarkRunning(conversation.Id);
            return await _queue.EnqueueTaskAsync(
                token => CompactCoreAsync(conversation, settings, trigger, token),
                cancellationToken);
        }
        finally
        {
            _compactionTracker.MarkIdle(conversation.Id);
        }
    }

    private async Task<AiContextFitResult> CompactCoreAsync(
        Conversation conversation,
        ContextSettings settings,
        AiCompactionTrigger trigger,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var active = AiContextPromptBuilder.GetActiveMessages(conversation, pendingMessage: null);
        if (active.Count == 0)
        {
            var emptyTokens = EstimateActiveContextTokens(conversation);
            return new AiContextFitResult
            {
                Decision = AiContextDecision.Normal,
                TokensBefore = emptyTokens,
                TokensAfter = emptyTokens,
                SummaryThroughMessageId = conversation.SummaryThroughMessageId
            };
        }

        var originalSystemTokens = AiTokenEstimator.EstimateTokens(conversation.SystemPrompt);
        var stateTokens = AiTokenEstimator.EstimateTokens(AiContextPromptBuilder.BuildSessionStateBlock(conversation));
        var oldSummaryTokens = AiTokenEstimator.EstimateTokens(conversation.Summary);
        var activeTokens = EstimateMessages(active);
        var beforeTokens = originalSystemTokens + stateTokens + oldSummaryTokens + activeTokens;

        var units = BuildUnits(active);
        var keptBudget = settings.LowWaterTokens
            - originalSystemTokens
            - stateTokens
            - SummaryMaxTokens
            - settings.ToolResultMaxTokens;
        if (keptBudget < 1)
        {
            keptBudget = 1;
        }

        var keptUnitStart = SelectKeptUnitStart(units, keptBudget);
        if (trigger == AiCompactionTrigger.Manual && keptUnitStart == 0 && units.Count > 1)
        {
            // A manual compaction is always allowed regardless of thresholds: if the whole
            // history fits under the low-water mark, keep the newest exchange and summarise the rest.
            keptUnitStart = units.Count - 1;
        }

        var keptStartIndex = units[keptUnitStart].StartIndex;
        var span = active.Take(keptStartIndex).ToList();
        if (span.Count == 0)
        {
            return new AiContextFitResult
            {
                Decision = AiContextDecision.Normal,
                TokensBefore = beforeTokens,
                TokensAfter = beforeTokens,
                SummaryThroughMessageId = conversation.SummaryThroughMessageId
            };
        }

        var kept = active.Skip(keptStartIndex).ToList();
        var transcript = FormatTranscript(span);

        string? summary;
        try
        {
            summary = await SummariseAsync(conversation, conversation.Summary, transcript, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Compaction summary call failed for conversation {ConversationId} ({Trigger}); hard-dropping instead",
                conversation.Id,
                trigger);
            return await HardDropCoreAsync(
                conversation,
                settings,
                trigger,
                "summary-call-failed",
                beforeTokens,
                cancellationToken);
        }

        if (string.IsNullOrWhiteSpace(summary))
        {
            _logger.LogWarning(
                "Compaction summary was empty for conversation {ConversationId} ({Trigger}); hard-dropping instead",
                conversation.Id,
                trigger);
            return await HardDropCoreAsync(
                conversation,
                settings,
                trigger,
                "empty-summary",
                beforeTokens,
                cancellationToken);
        }

        var summaryTokens = AiTokenEstimator.EstimateTokens(summary);
        var afterTokens = originalSystemTokens + stateTokens + summaryTokens + EstimateMessages(kept);

        // No compaction loop: if the summary did not reduce the context by at least 20 %, hard-drop.
        if (afterTokens >= (int)Math.Ceiling(beforeTokens * 0.8))
        {
            _logger.LogWarning(
                "Compaction summary did not reduce context for conversation {ConversationId} ({Before} -> {After} tokens); hard-dropping",
                conversation.Id,
                beforeTokens,
                afterTokens);
            return await HardDropCoreAsync(
                conversation,
                settings,
                trigger,
                "summary-did-not-reduce-context",
                beforeTokens,
                cancellationToken);
        }

        conversation.Summary = summary;
        conversation.SummaryThroughMessageId = span[^1].Id;
        conversation.SummaryUpdatedAt = DateTime.UtcNow;
        conversation.ContextTokens = null;
        await _db.SaveChangesAsync(cancellationToken);

        stopwatch.Stop();
        await AuditCompactionAsync(
            conversation,
            trigger,
            AiContextDecision.Compact,
            beforeTokens,
            afterTokens,
            conversation.SummaryThroughMessageId,
            stopwatch.ElapsedMilliseconds,
            cancellationToken);

        _logger.LogInformation(
            "Compacted conversation {ConversationId} ({Trigger}): {Before} -> {After} tokens, watermark {Watermark}, {DurationMs} ms",
            conversation.Id,
            trigger,
            beforeTokens,
            afterTokens,
            conversation.SummaryThroughMessageId,
            stopwatch.ElapsedMilliseconds);

        return new AiContextFitResult
        {
            Decision = AiContextDecision.Compact,
            TokensBefore = beforeTokens,
            TokensAfter = afterTokens,
            SummaryThroughMessageId = conversation.SummaryThroughMessageId
        };
    }

    private async Task<AiContextFitResult> HardDropCoreAsync(
        Conversation conversation,
        ContextSettings settings,
        AiCompactionTrigger trigger,
        string reason,
        int beforeTokens,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var active = AiContextPromptBuilder.GetActiveMessages(conversation, pendingMessage: null);
        var kept = active;
        var dropped = new List<ConversationMessage>();

        if (active.Count > 0)
        {
            var originalSystemTokens = AiTokenEstimator.EstimateTokens(conversation.SystemPrompt);
            var stateTokens = AiTokenEstimator.EstimateTokens(AiContextPromptBuilder.BuildSessionStateBlock(conversation));
            var budget = settings.LowWaterTokens - originalSystemTokens - stateTokens;
            if (budget < 1)
            {
                budget = 1;
            }

            var units = BuildUnits(active);
            var keptUnitStart = SelectKeptUnitStart(units, budget);

            // A hard drop is a fallback: keep only the last exchange when everything would fit.
            if (units.Count > 1 && keptUnitStart == 0)
            {
                keptUnitStart = units.Count - 1;
            }

            var keptStartIndex = units[keptUnitStart].StartIndex;
            dropped = active.Take(keptStartIndex).ToList();
            kept = active.Skip(keptStartIndex).ToList();
        }

        if (dropped.Count > 0)
        {
            conversation.SummaryThroughMessageId = dropped[^1].Id;
        }

        conversation.Summary = null;
        conversation.SummaryUpdatedAt = DateTime.UtcNow;
        conversation.ContextTokens = null;
        await _db.SaveChangesAsync(cancellationToken);

        var afterTokens = EstimateActiveContextTokens(conversation);
        stopwatch.Stop();
        await AuditCompactionAsync(
            conversation,
            trigger,
            AiContextDecision.HardDrop,
            beforeTokens,
            afterTokens,
            conversation.SummaryThroughMessageId,
            stopwatch.ElapsedMilliseconds,
            cancellationToken);

        _logger.LogWarning(
            "Hard-dropped conversation {ConversationId} ({Trigger}, {Reason}): {Before} -> {After} tokens, watermark {Watermark}, {DurationMs} ms",
            conversation.Id,
            trigger,
            reason,
            beforeTokens,
            afterTokens,
            conversation.SummaryThroughMessageId,
            stopwatch.ElapsedMilliseconds);

        return new AiContextFitResult
        {
            Decision = AiContextDecision.HardDrop,
            TokensBefore = beforeTokens,
            TokensAfter = afterTokens,
            SummaryThroughMessageId = conversation.SummaryThroughMessageId
        };
    }

    private async Task<string?> SummariseAsync(
        Conversation conversation,
        string? existingSummary,
        string transcript,
        CancellationToken cancellationToken)
    {
        var body = new StringBuilder();
        body.AppendLine("<existing rolling summary, if any>");
        body.AppendLine(string.IsNullOrWhiteSpace(existingSummary) ? "(none)" : existingSummary);
        body.AppendLine();
        body.AppendLine("<transcript of the span being compacted>");
        body.Append(transcript);

        var request = new LlmRequest
        {
            Model = conversation.Model,
            Messages = [new LlmMessage("user", body.ToString())],
            SystemPrompt = SummaryPrompt,
            Temperature = 0.2,
            MaxTokens = SummaryMaxTokens,
            Think = false
        };

        var response = await _ollamaClient.ChatAsync(request, cancellationToken);
        var content = response.Message.Content?.Trim();
        if (string.IsNullOrWhiteSpace(content))
        {
            return null;
        }

        return AiTokenEstimator.TruncateToTokenBudget(content, SummaryMaxTokens);
    }

    private async Task<ContextSettings> LoadSettingsAsync(CancellationToken cancellationToken)
    {
        var window = await _settingsProvider.GetContextWindowTokensAsync(cancellationToken);
        if (window <= 0)
        {
            window = AiContextDefaults.ContextWindowTokens;
        }

        var outputReserve = await _settingsProvider.GetOutputReserveTokensAsync(cancellationToken);
        if (outputReserve < 0)
        {
            outputReserve = AiContextDefaults.OutputReserveTokens;
        }

        var safetyMargin = await _settingsProvider.GetSafetyMarginTokensAsync(cancellationToken);
        if (safetyMargin < 0)
        {
            safetyMargin = AiContextDefaults.SafetyMarginTokens;
        }

        var highWater = await _settingsProvider.GetHighWaterTokensAsync(cancellationToken);
        if (highWater <= 0)
        {
            highWater = AiContextDefaults.HighWaterTokens;
        }

        var lowWater = await _settingsProvider.GetLowWaterTokensAsync(cancellationToken);
        if (lowWater < 0)
        {
            lowWater = AiContextDefaults.LowWaterTokens;
        }

        var minGrowth = await _settingsProvider.GetMinGrowthSinceCompactionAsync(cancellationToken);
        if (minGrowth < 0)
        {
            minGrowth = AiContextDefaults.MinGrowthSinceCompaction;
        }

        var toolReserve = await _settingsProvider.GetToolResultMaxTokensAsync(cancellationToken);
        if (toolReserve < 0)
        {
            toolReserve = AiContextDefaults.ToolResultMaxTokens;
        }

        return new ContextSettings(window, outputReserve, safetyMargin, highWater, lowWater, minGrowth, toolReserve);
    }

    private static int ComputeProjectedTokens(
        Conversation conversation,
        ContextSettings settings,
        ConversationMessage? pendingMessage,
        ConversationMessage? assistantMessage)
    {
        if (conversation.ContextTokens is { } contextTokens)
        {
            var ordered = conversation.Messages.OrderBy(m => m.CreatedAt).ToList();
            var lastAssistant = assistantMessage
                ?? ordered
                    .Where(m => string.Equals(m.Role, "assistant", StringComparison.OrdinalIgnoreCase))
                    .LastOrDefault();
            var pending = pendingMessage is null ? 0 : AiTokenEstimator.EstimateTokens(pendingMessage.Content);

            // ContextTokens measured the prompt that produced the last assistant message.
            // Everything recorded after it — its own reply, tool results, a new user message — is
            // not in that figure and must be added, or a tool-heavy iteration is projected far too
            // low and compaction never triggers.
            int start;
            if (lastAssistant is null || assistantMessage is not null)
            {
                // No assistant message yet, or the just-generated reply is the newest message.
                start = ordered.Count;
            }
            else
            {
                var index = ordered.FindIndex(m => m.Id == lastAssistant.Id);
                start = index < 0 ? ordered.Count : index + 1;
            }

            var since = 0;
            for (var i = start; i < ordered.Count; i++)
            {
                var message = ordered[i];
                if (pendingMessage is not null && message.Id == pendingMessage.Id)
                {
                    continue; // counted through `pending`, never twice
                }

                since += AiTokenEstimator.EstimateTokens(message.Content);
            }

            return contextTokens
                + since
                + AiTokenEstimator.EstimateTokens(lastAssistant?.Content)
                + pending
                + settings.ToolResultMaxTokens;
        }

        return EstimateActiveContextTokens(conversation, pendingMessage, assistantMessage)
            + settings.ToolResultMaxTokens;
    }

    private static int EstimateActiveContextTokens(
        Conversation conversation,
        ConversationMessage? pendingMessage = null,
        ConversationMessage? extraMessage = null)
    {
        var tokens = AiTokenEstimator.EstimateTokens(AiContextPromptBuilder.BuildSystemPrompt(conversation));
        var active = AiContextPromptBuilder.GetActiveMessages(conversation, pendingMessage);
        tokens += EstimateMessages(active);
        if (extraMessage is not null && active.All(m => m.Id != extraMessage.Id))
        {
            tokens += AiTokenEstimator.EstimateTokens(extraMessage.Content);
        }

        return tokens;
    }

    private static int EstimateMessages(IEnumerable<ConversationMessage> messages)
    {
        var tokens = 0;
        foreach (var message in messages)
        {
            tokens += AiTokenEstimator.EstimateTokens(message.Content);
        }

        return tokens;
    }

    private static bool HasGrowthSinceCompaction(
        Conversation conversation,
        ContextSettings settings,
        params ConversationMessage?[] extraMessages)
    {
        if (!conversation.SummaryUpdatedAt.HasValue)
        {
            return true;
        }

        var since = conversation.SummaryUpdatedAt.Value;
        var seen = new HashSet<Guid>(conversation.Messages.Select(m => m.Id));
        var growth = 0;

        foreach (var message in conversation.Messages)
        {
            if (message.CreatedAt > since)
            {
                growth += AiTokenEstimator.EstimateTokens(message.Content);
            }
        }

        foreach (var message in extraMessages)
        {
            if (message is not null && message.CreatedAt > since && seen.Add(message.Id))
            {
                growth += AiTokenEstimator.EstimateTokens(message.Content);
            }
        }

        return growth >= settings.MinGrowthSinceCompaction;
    }

    /// <summary>
    /// True when the tail of the active history is a tool call that has no result yet. A tool
    /// message whose result was recorded is history, not a pending call: a conversation that has
    /// ever used a tool must still be able to compact at the top of an agent-loop iteration.
    /// </summary>
    private static bool HasPendingToolCall(Conversation conversation)
    {
        var active = AiContextPromptBuilder.GetActiveMessages(conversation, pendingMessage: null);
        for (var i = active.Count - 1; i >= 0; i--)
        {
            var message = active[i];
            if (IsToolMessage(message) || string.Equals(message.Role, "tool_call", StringComparison.OrdinalIgnoreCase))
            {
                // A record of a result belongs to the assistant call before it; keep walking back.
                continue;
            }

            if (!string.Equals(message.Role, "assistant", StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(message.ToolCallsJson))
            {
                return false; // the newest non-tool message is an ordinary answer: nothing is pending
            }

            var requested = ReadToolCallIds(message.ToolCallsJson);
            if (requested.Count == 0)
            {
                return false;
            }

            var answered = new HashSet<string>(StringComparer.Ordinal);
            for (var j = i + 1; j < active.Count; j++)
            {
                var result = active[j];
                if (IsToolMessage(result) && !string.IsNullOrWhiteSpace(result.ToolCallId))
                {
                    answered.Add(result.ToolCallId!);
                }
            }

            return requested.Any(id => !answered.Contains(id));
        }

        return false;
    }

    private static List<string> ReadToolCallIds(string toolCallsJson)
    {
        var ids = new List<string>();
        try
        {
            using var document = JsonDocument.Parse(toolCallsJson);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return ids;
            }

            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind == JsonValueKind.Object
                    && element.TryGetProperty("id", out var idElement)
                    && idElement.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(idElement.GetString()))
                {
                    ids.Add(idElement.GetString()!);
                }
            }
        }
        catch (JsonException)
        {
            return ids;
        }

        return ids;
    }

    private static List<MessageUnit> BuildUnits(IReadOnlyList<ConversationMessage> messages)
    {
        var units = new List<MessageUnit>();
        var current = new List<ConversationMessage>();
        var startIndex = 0;

        for (var i = 0; i < messages.Count; i++)
        {
            var message = messages[i];
            var attachesToPrevious = current.Count > 0 && IsToolMessage(message);
            if (current.Count > 0 && !attachesToPrevious)
            {
                units.Add(CreateUnit(startIndex, i - 1, current));
                current = new List<ConversationMessage>();
                startIndex = i;
            }

            current.Add(message);
        }

        if (current.Count > 0)
        {
            units.Add(CreateUnit(startIndex, messages.Count - 1, current));
        }

        return units;
    }

    private static bool IsToolMessage(ConversationMessage message)
        => string.Equals(message.Role, "tool", StringComparison.OrdinalIgnoreCase)
            || string.Equals(message.Role, "tool_result", StringComparison.OrdinalIgnoreCase);

    private static MessageUnit CreateUnit(
        int startIndex,
        int endIndex,
        List<ConversationMessage> messages)
    {
        var tokens = 0;
        foreach (var message in messages)
        {
            tokens += AiTokenEstimator.EstimateTokens(message.Content);
        }

        return new MessageUnit(startIndex, endIndex, tokens);
    }

    private static int SelectKeptUnitStart(IReadOnlyList<MessageUnit> units, int budgetTokens)
    {
        if (units.Count == 0)
        {
            return 0;
        }

        var used = 0;
        var start = units.Count;
        for (var i = units.Count - 1; i >= 0; i--)
        {
            var unit = units[i];
            if (start == units.Count && unit.Tokens > budgetTokens)
            {
                // Always keep the newest exchange even if it alone exceeds the budget.
                start = i;
                used = unit.Tokens;
                continue;
            }

            if (used + unit.Tokens > budgetTokens)
            {
                break;
            }

            used += unit.Tokens;
            start = i;
        }

        return start == units.Count ? units.Count - 1 : start;
    }

    private static string FormatTranscript(IReadOnlyList<ConversationMessage> span)
    {
        var builder = new StringBuilder();
        foreach (var message in span)
        {
            builder.Append(message.Role).Append(": ").Append(message.Content).AppendLine();
        }

        return builder.ToString();
    }

    private async Task AuditCompactionAsync(
        Conversation conversation,
        AiCompactionTrigger trigger,
        AiContextDecision decision,
        int beforeTokens,
        int afterTokens,
        Guid? watermark,
        long durationMs,
        CancellationToken cancellationToken)
    {
        try
        {
            await _auditLogger.LogAsync(new AuditEntry
            {
                Caller = CallerContext.CreateSystemContext(),
                ModuleId = "dotnetcloud.ai",
                Action = AuditAction.Update,
                EntityType = "Conversation",
                EntityId = conversation.Id,
                Description = string.Create(
                    CultureInfo.InvariantCulture,
                    $"compact-context:{trigger}:{decision}:{beforeTokens}->{afterTokens}:ms={durationMs}:wm={watermark}")
            }, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to audit AI context compaction for conversation {ConversationId}", conversation.Id);
        }
    }

    private sealed record ContextSettings(
        int ContextWindowTokens,
        int OutputReserveTokens,
        int SafetyMarginTokens,
        int HighWaterTokens,
        int LowWaterTokens,
        int MinGrowthSinceCompaction,
        int ToolResultMaxTokens);

    private sealed record MessageUnit(int StartIndex, int EndIndex, int Tokens);
}
