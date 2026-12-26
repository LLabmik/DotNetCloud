using System.Text.Json;
using System.Text.RegularExpressions;
using DotNetCloud.Modules.AI.Web.Services;
using DotNetCloud.Modules.Sdk.Web;
using DotNetCloud.UI.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace DotNetCloud.Modules.AI.Web.Pages;

/// <summary>
/// Code-behind for the AI Assistant module UI.
/// </summary>
/// <remarks>
/// <para>
/// The same single-document chat UI the module shipped as plain JavaScript, ported to Razor
/// components: a conversation sidebar, a streaming message list and a composer. The response is
/// Server-Sent Events, pumped by <c>js/dncModuleFrame.js</c> because <c>HttpClient</c> cannot surface a
/// streaming body in WebAssembly.
/// </para>
/// <para>
/// Assistant answers are Markdown: they go through the shared <see cref="IMarkdownRenderer"/>, which
/// sanitises the HTML, and every link is forced to open outside the frame.
/// </para>
/// </remarks>
public partial class Ai : ComponentBase, IAsyncDisposable
{
    private static readonly TimeSpan StreamSilenceLimit = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan WatchdogInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan CopiedResetDelay = TimeSpan.FromSeconds(2);
    private const string ChatMode = "chat";
    private const string AdminMode = "admin";
    private const int AdminOutputDisplayLimit = 4_000;

    private readonly List<AiConversationDto> _conversations = [];
    private readonly List<ChatMessage> _messages = [];

    private Guid? _activeId;
    private string _defaultModel = string.Empty;
    private bool _modelHealthy = true;
    private bool _loading;
    private bool _helpOpen;
    private string? _error;

    private bool _isAdministrator;
    private string _conversationMode = ChatMode;
    private bool _adminModeBusy;
    private AdminConfirmationPrompt? _adminPrompt;
    private bool _adminDecisionBusy;
    private string? _adminDecisionNotice;
    private string? _adminDecisionOutput;
    private FileWritePrompt? _fileWritePrompt;
    private bool _fileWriteDecisionBusy;
    private string? _fileWriteDecisionNotice;

    private bool _streaming;
    private string _pendingText = string.Empty;
    private string _pendingThinking = string.Empty;
    private int? _queuePosition;
    private int? _queueTotal;
    private DateTimeOffset _lastChunkAt;
    private bool _watchdogArmed;
    private CancellationTokenSource? _watchdog;
    private bool _scrollPending;

    private string _input = string.Empty;
    private Guid? _renamingId;
    private string _renameTitle = string.Empty;
    private Guid? _confirmDeleteId;
    private string? _copiedKey;

    private int _contextTokens;
    private int _contextWindowTokens;
    private int _highWaterTokens;
    private string _compactionState = "idle";
    private Guid? _summaryThroughMessageId;
    private bool _canCompact;
    private bool _compactedChip;
    private int _compactedChipTokens;
    private int? _compactionPosition;
    private int? _compactionTotal;
    private CancellationTokenSource? _compactionPoll;
    private int _openRequestVersion;

    private DotNetObjectReference<Ai>? _self;

    [Inject]
    private AiApi Api { get; set; } = default!;

    [Inject]
    private ModuleFrameBridge Bridge { get; set; } = default!;

    [Inject]
    private ModuleStreamClient Stream { get; set; } = default!;

    [Inject]
    private IMarkdownRenderer Markdown { get; set; } = default!;

    [Inject]
    private IJSRuntime Js { get; set; } = default!;

    private bool ShowWelcome => !_helpOpen && _activeId is null;

    private bool ShowChat => !_helpOpen && _activeId is not null;

    private bool CompactionBusy => !string.Equals(_compactionState, "idle", StringComparison.OrdinalIgnoreCase);

    private bool CanCompactNow => !_loading && !CompactionBusy && _canCompact;

    private bool IsAdminMode => string.Equals(_conversationMode, AdminMode, StringComparison.OrdinalIgnoreCase);

    private bool CanToggleAdminMode =>
        _isAdministrator && _activeId is not null && !_streaming && !_loading && !_adminModeBusy;

    private int ContextPercent => _contextWindowTokens > 0
        ? Math.Clamp((int)Math.Round(_contextTokens * 100.0 / _contextWindowTokens), 0, 100)
        : 0;

    private int HighWaterPercent => _contextWindowTokens > 0
        ? Math.Clamp((int)Math.Round(_highWaterTokens * 100.0 / _contextWindowTokens), 0, 100)
        : 0;

    private string ContextTooltip => _summaryThroughMessageId is not null
        ? "Older turns are summarised to keep the chat fast."
        : "How much of the model's context window this conversation uses.";

    /// <inheritdoc />
    protected override async Task OnInitializedAsync()
    {
        Stream.Received += OnStreamEvent;
        Stream.Failed += OnStreamFailed;
        Stream.Completed += OnStreamCompleted;

        _loading = true;

        try
        {
            _conversations.AddRange(await Api.ListConversationsAsync());
        }
        catch (Exception ex) when (ex is ModuleApiException or HttpRequestException)
        {
            _error = ex.Message;
        }

        try
        {
            var settings = await Api.GetSettingsAsync();
            _defaultModel = settings?.DefaultModel ?? string.Empty;
            _isAdministrator = settings?.IsAdministrator ?? false;
        }
        catch (Exception ex) when (ex is ModuleApiException or HttpRequestException)
        {
            // A missing settings read only costs the model label and the admin-mode button.
        }

        _modelHealthy = await Api.IsModelHealthyAsync();
        _loading = false;
    }

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            await Bridge.InitializeAsync();
            _self = DotNetObjectReference.Create(this);
            await Js.InvokeVoidAsync("dncModuleFrame.bindEnterToSend", "ai-input", _self);
        }

        if (_scrollPending)
        {
            _scrollPending = false;
            await Bridge.ScrollToBottomAsync("ai-messages");
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        Stream.Received -= OnStreamEvent;
        Stream.Failed -= OnStreamFailed;
        Stream.Completed -= OnStreamCompleted;

        StopWatchdog();
        CancelCompactionPoll();
        await Stream.StopAsync();
        _self?.Dispose();
        _self = null;
    }

    /// <summary>Enter in the composer sends the message; Shift+Enter keeps its newline.</summary>
    /// <returns>A task that completes when the message was sent.</returns>
    [JSInvokable]
    public Task OnComposerEnter() => SendAsync();

    // ── Conversations ───────────────────────────────────────

    private async Task NewChatAsync()
    {
        if (_loading || _streaming)
        {
            return;
        }

        _error = null;
        _loading = true;

        try
        {
            var conversation = await Api.CreateConversationAsync("New Chat");
            if (conversation is null)
            {
                _error = "Failed to create the conversation.";
                return;
            }

            _conversations.Insert(0, conversation with { Title = "New Conversation" });
            _activeId = conversation.Id;
            _messages.Clear();
            ApplyContext(conversation);
            ApplyMode(conversation.Mode);
            ClearAdminPrompt();
            ClearFileWritePrompt();
            _compactedChip = false;
            CancelCompactionPoll();
            _scrollPending = true;
        }
        catch (Exception ex) when (ex is ModuleApiException or HttpRequestException)
        {
            _error = ex.Message;
        }
        finally
        {
            _loading = false;
        }
    }

    private async Task OpenConversationAsync(Guid conversationId)
    {
        if (_streaming)
        {
            return;
        }

        _error = null;
        _helpOpen = false;
        var requestVersion = ++_openRequestVersion;

        try
        {
            var detail = await Api.GetConversationAsync(conversationId);
            if (requestVersion != _openRequestVersion)
            {
                // A newer open request superseded this one; its result must not overwrite the view.
                return;
            }

            if (detail is null)
            {
                _error = "Failed to load the conversation.";
                return;
            }

            _activeId = detail.Id;
            _messages.Clear();
            _messages.AddRange(detail.Messages
                .Where(m => !string.Equals(m.Role, "tool", StringComparison.OrdinalIgnoreCase))
                .Where(m => !string.IsNullOrWhiteSpace(m.Content))
                .Select(ToChatMessage));
            ApplyContext(detail);
            ApplyMode(detail.Mode);
            ClearAdminPrompt();
            ClearFileWritePrompt();
            _compactedChip = false;
            CancelCompactionPoll();
            if (CompactionBusy)
            {
                _ = StartCompactionPollingAsync();
            }

            _scrollPending = true;
        }
        catch (Exception ex) when (ex is ModuleApiException or HttpRequestException)
        {
            _error = ex.Message;
        }
    }

    private void StartRenaming(AiConversationDto conversation)
    {
        _renamingId = conversation.Id;
        _renameTitle = conversation.Title;
    }

    private async Task OnRenameKeyDown(KeyboardEventArgs args)
    {
        if (string.Equals(args.Key, "Enter", StringComparison.Ordinal))
        {
            await CommitRenameAsync();
        }
        else if (string.Equals(args.Key, "Escape", StringComparison.Ordinal))
        {
            _renamingId = null;
        }
    }

    private async Task CommitRenameAsync()
    {
        if (_renamingId is not { } conversationId)
        {
            return;
        }

        var title = _renameTitle.Trim();
        _renamingId = null;

        var conversation = _conversations.FirstOrDefault(item => item.Id == conversationId);
        if (conversation is null || title.Length == 0 || title == conversation.Title)
        {
            return;
        }

        try
        {
            await Api.RenameConversationAsync(conversationId, title);

            ReplaceConversation(conversationId, item => item with { Title = title });
        }
        catch (Exception ex) when (ex is ModuleApiException or HttpRequestException)
        {
            _error = ex.Message;
        }
    }

    private async Task DeleteConversationAsync(Guid conversationId)
    {
        _confirmDeleteId = null;

        if (_streaming)
        {
            return;
        }

        try
        {
            await Api.DeleteConversationAsync(conversationId);
            _conversations.RemoveAll(item => item.Id == conversationId);

            if (_activeId == conversationId)
            {
                _activeId = null;
                _messages.Clear();
                CancelCompactionPoll();
                _compactionState = "idle";
                _compactionPosition = null;
                _compactionTotal = null;
            }
        }
        catch (Exception ex) when (ex is ModuleApiException or HttpRequestException)
        {
            _error = ex.Message;
        }
    }

    // ── Streaming ───────────────────────────────────────────

    private async Task SendAsync()
    {
        var text = _input.Trim();
        if (text.Length == 0 || _activeId is not { } conversationId || _streaming)
        {
            return;
        }

        _error = null;
        _pendingText = string.Empty;
        _pendingThinking = string.Empty;
        _queuePosition = null;
        _queueTotal = null;
        ClearFileWritePrompt();

        _messages.Add(new ChatMessage($"local-{Guid.NewGuid():N}", IsUser: true, text));
        _input = string.Empty;
        _streaming = true;
        _scrollPending = true;

        StartWatchdog();

        try
        {
            await Stream.StartAsync(AiApi.StreamUrl(conversationId), new { message = text });
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
            _error = "The assistant is unavailable right now.";
            FinishStreaming();
        }
    }

    private async Task AbortStreamAsync()
    {
        await Stream.StopAsync();
        StopWatchdog();
        _streaming = false;
        _pendingText = string.Empty;
        _pendingThinking = string.Empty;
        _queuePosition = null;
        _queueTotal = null;
        _scrollPending = true;
    }

    private void OnStreamEvent(string payload)
    {
        if (string.IsNullOrWhiteSpace(payload) || payload == "[DONE]")
        {
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;

            var status = GetString(root, "status");

            if (string.Equals(status, "error", StringComparison.OrdinalIgnoreCase))
            {
                var streamError = GetString(root, "error");
                _ = InvokeAsync(() =>
                {
                    _error = string.IsNullOrWhiteSpace(streamError)
                        ? "The assistant request failed."
                        : streamError;
                    FinishStreaming();
                    StateHasChanged();
                });
                return;
            }

            if (string.Equals(status, "context", StringComparison.OrdinalIgnoreCase))
            {
                // The document is disposed when this method returns; clone the frame so the
                // deferred render does not read a disposed JsonElement.
                var contextFrame = root.Clone();
                _ = InvokeAsync(() =>
                {
                    ApplyContextFrame(contextFrame);
                    StateHasChanged();
                });
                return;
            }

            if (string.Equals(status, "compacting", StringComparison.OrdinalIgnoreCase))
            {
                _ = InvokeAsync(() =>
                {
                    _compactionState = "running";
                    _ = StartCompactionPollingAsync();
                    StateHasChanged();
                });
                return;
            }

            if (string.Equals(status, "queued", StringComparison.OrdinalIgnoreCase))
            {
                _queuePosition = GetInt(root, "position") ?? 1;
                _queueTotal = GetInt(root, "total") ?? 1;
                _lastChunkAt = DateTimeOffset.UtcNow;
                _ = InvokeAsync(StateHasChanged);
                return;
            }

            if (string.Equals(status, "admin_confirmation", StringComparison.OrdinalIgnoreCase))
            {
                var confirmationId = GetString(root, "adminConfirmationId");
                var operation = GetString(root, "adminOperation") ?? string.Empty;
                var summary = GetString(root, "adminOperationSummary") ?? operation;
                if (!string.IsNullOrWhiteSpace(confirmationId))
                {
                    _ = InvokeAsync(() =>
                    {
                        _adminPrompt = new AdminConfirmationPrompt(confirmationId, operation, summary);
                        _adminDecisionNotice = null;
                        _adminDecisionOutput = null;
                        StateHasChanged();
                    });
                }

                return;
            }

            if (string.Equals(status, "file_write_confirmation", StringComparison.OrdinalIgnoreCase))
            {
                var confirmationId = GetString(root, "fileWriteConfirmationId");
                var action = GetString(root, "fileWriteAction") ?? string.Empty;
                var fileName = GetString(root, "fileWriteFileName") ?? string.Empty;
                var summary = GetString(root, "fileWriteSummary") ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(confirmationId))
                {
                    _ = InvokeAsync(() =>
                    {
                        _fileWritePrompt = new FileWritePrompt(confirmationId, action, fileName, summary);
                        _fileWriteDecisionNotice = null;
                        StateHasChanged();
                    });
                }

                return;
            }

            if (string.Equals(status, "consent_required", StringComparison.OrdinalIgnoreCase))
            {
                var scopes = GetStringArray(root, "requiredScopes");
                _ = InvokeAsync(async () =>
                {
                    if (scopes.Length > 0)
                    {
                        await Bridge.RequestConsentAsync(scopes);
                    }

                    _error = "The assistant is asking for permission — press Approve in the permission bar at the top of this page, then try again.";
                    StateHasChanged();
                });
                return;
            }

            _queuePosition = null;
            _queueTotal = null;

            var thinking = GetString(root, "thinking");
            if (!string.IsNullOrEmpty(thinking))
            {
                _pendingThinking += thinking;
            }

            var content = GetString(root, "content");
            if (!string.IsNullOrEmpty(content))
            {
                _pendingText += content;

                // The watchdog only arms once real model output arrives: a cold model load can take a
                // minute and must not be mistaken for a hang.
                _watchdogArmed = true;
            }

            if (!string.IsNullOrEmpty(content) || !string.IsNullOrEmpty(thinking))
            {
                _lastChunkAt = DateTimeOffset.UtcNow;
                _scrollPending = true;
            }

            _ = InvokeAsync(StateHasChanged);
        }
        catch (JsonException)
        {
            // A malformed chunk is skipped rather than aborting the answer.
        }
    }

    private void OnStreamFailed(int status)
    {
        _error = status is 401 or 403
            ? "Your session has expired. Reload the page and try again."
            : "The assistant is unavailable right now.";

        _ = InvokeAsync(StateHasChanged);
    }

    private void OnStreamCompleted()
    {
        FinishStreaming();
    }

    private void FinishStreaming()
    {
        StopWatchdog();
        _streaming = false;
        _queuePosition = null;
        _queueTotal = null;

        var answer = _pendingText;
        _pendingText = string.Empty;
        _pendingThinking = string.Empty;

        if (answer.Length > 0 && _activeId is { } conversationId)
        {
            _messages.Add(new ChatMessage($"local-{Guid.NewGuid():N}", IsUser: false, answer));

            // The service auto-titles a new conversation from its first user message; mirror that here
            // so the sidebar does not keep showing "New Chat" until the next reload.
            var userMessages = _messages.Where(message => message.IsUser).ToList();
            if (userMessages.Count == 1)
            {
                var preview = userMessages[0].Content;
                var title = preview.Length > 60 ? preview[..60].TrimEnd() + "…" : preview;
                ReplaceConversation(conversationId, item => item with { Title = title });
            }
        }

        if (CompactionBusy)
        {
            _ = StartCompactionPollingAsync();
        }

        _scrollPending = true;
        _ = InvokeAsync(StateHasChanged);
    }

    // ── Administration ───────────────────────────────────────

    private async Task ToggleAdminModeAsync()
    {
        if (!CanToggleAdminMode || _activeId is not { } conversationId)
        {
            return;
        }

        var next = IsAdminMode ? ChatMode : AdminMode;
        _adminModeBusy = true;
        _error = null;
        StateHasChanged();

        try
        {
            await Api.SetConversationModeAsync(conversationId, next);
            _conversationMode = next;
            ClearAdminPrompt();
            ClearFileWritePrompt();
            _adminDecisionNotice = next == AdminMode
                ? "Admin mode enabled. Mutating administration operations still require your confirmation."
                : "Admin mode disabled. The assistant is back to normal chat mode.";
            ReplaceConversation(conversationId, item => item with { Mode = next });
        }
        catch (ModuleApiException ex)
        {
            _error = ex.Message;
        }
        catch (HttpRequestException)
        {
            _error = "The assistant is unavailable right now.";
        }
        finally
        {
            _adminModeBusy = false;
            StateHasChanged();
        }
    }

    private async Task ConfirmAdminOperationAsync()
    {
        if (_adminDecisionBusy || _adminPrompt is not { } prompt || _activeId is not { } conversationId)
        {
            return;
        }

        _adminDecisionBusy = true;
        _error = null;
        StateHasChanged();

        try
        {
            var result = await Api.ConfirmAdminOperationAsync(conversationId, prompt.ToolCallId);
            _adminPrompt = null;
            _adminDecisionOutput = TruncateAdminOutput(result?.Output);
            _adminDecisionNotice = result?.Success == true
                ? "Administration operation confirmed and executed."
                : DescribeAdminDecision(result, "The administration operation could not be confirmed.");
        }
        catch (ModuleApiException ex)
        {
            _error = ex.Message;
        }
        catch (HttpRequestException)
        {
            _error = "The assistant is unavailable right now.";
        }
        finally
        {
            _adminDecisionBusy = false;
            StateHasChanged();
        }
    }

    private async Task DeclineAdminOperationAsync()
    {
        if (_adminDecisionBusy || _adminPrompt is not { } prompt || _activeId is not { } conversationId)
        {
            return;
        }

        _adminDecisionBusy = true;
        _error = null;
        StateHasChanged();

        try
        {
            var result = await Api.DeclineAdminOperationAsync(conversationId, prompt.ToolCallId);
            _adminPrompt = null;
            _adminDecisionOutput = null;
            _adminDecisionNotice = result?.Success == true
                ? "Administration operation declined. Nothing was executed."
                : DescribeAdminDecision(result, "The administration operation could not be declined.");
        }
        catch (ModuleApiException ex)
        {
            _error = ex.Message;
        }
        catch (HttpRequestException)
        {
            _error = "The assistant is unavailable right now.";
        }
        finally
        {
            _adminDecisionBusy = false;
            StateHasChanged();
        }
    }

    private void ApplyMode(string? mode) => _conversationMode = NormalizeMode(mode);

    private void ClearAdminPrompt()
    {
        _adminPrompt = null;
        _adminDecisionNotice = null;
        _adminDecisionOutput = null;
    }

    private void ClearFileWritePrompt()
    {
        _fileWritePrompt = null;
        _fileWriteDecisionNotice = null;
    }

    private async Task ConfirmFileWriteAsync()
    {
        if (_fileWriteDecisionBusy || _fileWritePrompt is not { } prompt || _activeId is not { } conversationId)
        {
            return;
        }

        _fileWriteDecisionBusy = true;
        _error = null;
        StateHasChanged();

        try
        {
            var result = await Api.ConfirmFileWriteAsync(conversationId, prompt.ToolCallId);
            _fileWritePrompt = null;
            if (result?.RequiredScopes is { Count: > 0 } scopes)
            {
                // The write was refused for a missing consent (files:write): ask the shell to
                // show its permission bar so the user can approve it and try again.
                await Bridge.RequestConsentAsync([.. scopes]);
                _fileWriteDecisionNotice = "The assistant needs permission to change your files — "
                    + "press Approve in the permission bar at the top of this page, then ask again.";
            }
            else
            {
                _fileWriteDecisionNotice = result?.Success == true
                    ? (string.IsNullOrWhiteSpace(result.Output)
                        ? "File write confirmed and executed."
                        : result.Output)
                    : DescribeFileWriteDecision(result, "The file write could not be confirmed.");
            }
        }
        catch (ModuleApiException ex)
        {
            _error = ex.Message;
        }
        catch (HttpRequestException)
        {
            _error = "The assistant is unavailable right now.";
        }
        finally
        {
            _fileWriteDecisionBusy = false;
            StateHasChanged();
        }
    }

    private async Task DeclineFileWriteAsync()
    {
        if (_fileWriteDecisionBusy || _fileWritePrompt is not { } prompt || _activeId is not { } conversationId)
        {
            return;
        }

        _fileWriteDecisionBusy = true;
        _error = null;
        StateHasChanged();

        try
        {
            var result = await Api.DeclineFileWriteAsync(conversationId, prompt.ToolCallId);
            _fileWritePrompt = null;
            _fileWriteDecisionNotice = result?.Success == true
                ? "File write declined. Nothing was written."
                : DescribeFileWriteDecision(result, "The file write could not be declined.");
        }
        catch (ModuleApiException ex)
        {
            _error = ex.Message;
        }
        catch (HttpRequestException)
        {
            _error = "The assistant is unavailable right now.";
        }
        finally
        {
            _fileWriteDecisionBusy = false;
            StateHasChanged();
        }
    }

    private static string DescribeFileWriteDecision(AiFileWriteDecisionDto? result, string fallback)
    {
        if (result is null)
        {
            return fallback;
        }

        if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
        {
            return result.ErrorMessage;
        }

        return result.Status switch
        {
            "expired" => "This confirmation has expired. Nothing was written.",
            "confirmed" or "declined" => "This confirmation was already decided.",
            "not_found" => "This confirmation is no longer available.",
            "forbidden" => "Only the user who proposed this file write can confirm it.",
            _ => fallback
        };
    }

    private static string NormalizeMode(string? mode) =>
        string.Equals(mode, AdminMode, StringComparison.OrdinalIgnoreCase) ? AdminMode : ChatMode;

    private static string? TruncateAdminOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }

        return output.Length <= AdminOutputDisplayLimit
            ? output
            : output[..AdminOutputDisplayLimit] + "\n…";
    }

    private static string DescribeAdminDecision(AiAdminDecisionDto? result, string fallback)
    {
        if (result is null)
        {
            return fallback;
        }

        if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
        {
            return result.ErrorMessage;
        }

        return result.Status switch
        {
            "expired" => "This confirmation has expired. Nothing was executed.",
            "confirmed" or "declined" => "This confirmation was already decided.",
            "not_found" => "This confirmation is no longer available.",
            "forbidden" => "Only the administrator who proposed this operation can confirm it.",
            _ => fallback
        };
    }

    // ── Context ─────────────────────────────────────────────

    private async Task CompactNowAsync()
    {
        if (!CanCompactNow || _activeId is not { } conversationId)
        {
            return;
        }

        _error = null;
        _compactedChip = false;
        _compactionPosition = null;
        _compactionTotal = null;
        _compactionState = "queued";
        StateHasChanged();

        try
        {
            var result = await Api.CompactConversationAsync(conversationId);
            _compactionState = NormalizeCompactionState(result?.CompactionState ?? "queued");
            if (result is not null && result.Position > 0)
            {
                _compactionPosition = result.Position;
                _compactionTotal = result.Total > 0 ? result.Total : 1;
            }

            await InvokeAsync(StateHasChanged);
            _ = StartCompactionPollingAsync();
        }
        catch (ModuleApiException ex)
        {
            _compactionState = "idle";
            _error = ex.Message;
            await InvokeAsync(StateHasChanged);
        }
        catch (HttpRequestException)
        {
            _compactionState = "idle";
            _error = "The assistant is unavailable right now.";
            await InvokeAsync(StateHasChanged);
        }
    }

    private void ApplyContext(AiConversationDto conversation)
    {
        _contextTokens = conversation.ContextTokens ?? 0;
        if (conversation.ContextWindowTokens is { } window)
        {
            _contextWindowTokens = window;
        }

        if (conversation.HighWaterTokens is { } highWater)
        {
            _highWaterTokens = highWater;
        }

        _compactionState = NormalizeCompactionState(conversation.CompactionState);
        _summaryThroughMessageId = conversation.SummaryThroughMessageId;
        _canCompact = conversation.CanCompact;

        if (!CompactionBusy)
        {
            _compactionPosition = null;
            _compactionTotal = null;
        }
    }

    private void ApplyContextFrame(JsonElement root)
    {
        var wasBusy = CompactionBusy;
        var beforeTokens = _contextTokens;
        var beforeWatermark = _summaryThroughMessageId;

        _contextTokens = GetInt(root, "contextTokens") ?? _contextTokens;
        _contextWindowTokens = GetInt(root, "contextWindowTokens") ?? _contextWindowTokens;
        _highWaterTokens = GetInt(root, "highWaterTokens") ?? _highWaterTokens;
        _compactionState = NormalizeCompactionState(GetString(root, "compactionState") ?? _compactionState);
        _summaryThroughMessageId = GetGuid(root, "summaryThroughMessageId") ?? _summaryThroughMessageId;
        _canCompact = GetBool(root, "canCompact") ?? _canCompact;

        if (wasBusy && !CompactionBusy
            && (_summaryThroughMessageId != beforeWatermark || _contextTokens < beforeTokens))
        {
            _compactedChip = true;
            _compactedChipTokens = _contextTokens;
        }

        if (!CompactionBusy)
        {
            _compactionPosition = null;
            _compactionTotal = null;
        }
        else
        {
            _ = StartCompactionPollingAsync();
        }
    }

    private Task StartCompactionPollingAsync()
    {
        CancelCompactionPoll();
        var source = new CancellationTokenSource();
        _compactionPoll = source;
        return PollCompactionAsync(source.Token);
    }

    private void CancelCompactionPoll()
    {
        _compactionPoll?.Cancel();
        _compactionPoll?.Dispose();
        _compactionPoll = null;
    }

    private async Task PollCompactionAsync(CancellationToken cancellationToken)
    {
        try
        {
            for (var attempt = 0; attempt < 45; attempt++)
            {
                await Task.Delay(TimeSpan.FromSeconds(1.5), cancellationToken);

                if (_activeId is not { } conversationId)
                {
                    return;
                }

                var detail = await Api.GetConversationAsync(conversationId, cancellationToken);
                if (detail is null)
                {
                    return;
                }

                var keepPolling = false;
                await InvokeAsync(() =>
                {
                    var wasBusy = CompactionBusy;
                    var beforeTokens = _contextTokens;
                    var beforeWatermark = _summaryThroughMessageId;
                    ApplyContext(detail);

                    if (wasBusy && !CompactionBusy
                        && (_summaryThroughMessageId != beforeWatermark || _contextTokens < beforeTokens))
                    {
                        _compactedChip = true;
                        _compactedChipTokens = _contextTokens;
                    }

                    keepPolling = CompactionBusy;
                    StateHasChanged();
                });

                if (!keepPolling)
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled because the conversation changed, the component was disposed, or a new
            // stream started.
        }
        catch (Exception ex) when (ex is ModuleApiException or HttpRequestException)
        {
            // A transient poll failure stops the loop; the next context frame will refresh it.
        }
    }

    private static string NormalizeCompactionState(string? state) =>
        string.IsNullOrWhiteSpace(state) ? "idle" : state.ToLowerInvariant();

    private static string FormatTokens(int value) =>
        value.ToString("N0", System.Globalization.CultureInfo.CurrentCulture);

    private void StartWatchdog()
    {
        StopWatchdog();
        _watchdogArmed = false;
        _lastChunkAt = DateTimeOffset.UtcNow;

        var source = new CancellationTokenSource();
        _watchdog = source;
        _ = WatchdogLoopAsync(source.Token);
    }

    private void StopWatchdog()
    {
        _watchdog?.Cancel();
        _watchdog?.Dispose();
        _watchdog = null;
    }

    private async Task WatchdogLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(WatchdogInterval, cancellationToken);

                if (!_streaming)
                {
                    return;
                }

                if (_watchdogArmed && DateTimeOffset.UtcNow - _lastChunkAt > StreamSilenceLimit)
                {
                    _error = "The assistant stopped responding. Try again.";
                    await InvokeAsync(AbortStreamAsync);
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping the watchdog is the normal way out.
        }
    }

    // ── Copy ────────────────────────────────────────────────

    private Task CopyMarkdownAsync(ChatMessage message) => CopyAsync(message.Key, "md", message.Content);

    private Task CopyFormattedAsync(ChatMessage message) => CopyAsync(message.Key, "html", message.Content);

    private async Task CopyAsync(string key, string format, string content)
    {
        var copied = format == "md"
            ? await Bridge.CopyTextAsync(content)
            : await Bridge.CopyRenderedAsync($"ai-msg-{key}");

        if (!copied)
        {
            _error = "Copying to the clipboard is not available in this browser.";
            return;
        }

        _copiedKey = $"{key}:{format}";
        StateHasChanged();

        await Task.Delay(CopiedResetDelay);

        if (_copiedKey == $"{key}:{format}")
        {
            _copiedKey = null;
            StateHasChanged();
        }
    }

    // ── Help / helpers ──────────────────────────────────────

    private void OpenHelp()
    {
        _helpOpen = true;
        _scrollPending = true;
    }

    private void CloseHelp()
    {
        _helpOpen = false;
        _scrollPending = true;
    }

    /// <summary>
    /// Renders the assistant's Markdown as sanitised HTML, with every link forced to open in a new tab.
    /// </summary>
    /// <param name="markdown">The model's answer.</param>
    /// <returns>HTML that is safe to place in the page.</returns>
    /// <remarks>
    /// The shared renderer sanitises the markup, so no script or event handler survives. The frame
    /// itself must not navigate — a link click would replace the module UI — so anchors get
    /// <c>target="_blank"</c>; the shell's frame allows popups.
    /// </remarks>
    private string RenderMarkdown(string markdown)
    {
        if (string.IsNullOrEmpty(markdown))
        {
            return string.Empty;
        }

        var html = Markdown.RenderToHtml(markdown);
        return AnchorTag().Replace(html, "<a target=\"_blank\" rel=\"noopener noreferrer\" ");
    }

    [GeneratedRegex("<a\\s(?![^>]*target=)", RegexOptions.IgnoreCase)]
    private static partial Regex AnchorTag();

    private void ReplaceConversation(Guid conversationId, Func<AiConversationDto, AiConversationDto> update)
    {
        for (var index = 0; index < _conversations.Count; index++)
        {
            if (_conversations[index].Id == conversationId)
            {
                _conversations[index] = update(_conversations[index]);
            }
        }
    }

    private static ChatMessage ToChatMessage(AiMessageDto message) =>
        new(message.Id.ToString(), IsUser: string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase), message.Content);

    private static string FormatShortDate(DateTime value)
    {
        if (value == default)
        {
            return string.Empty;
        }

        var local = value.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(value, DateTimeKind.Utc).ToLocalTime()
            : value.ToLocalTime();

        return local.ToString("MMM d", System.Globalization.CultureInfo.CurrentCulture);
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string[] GetStringArray(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString())
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .Select(item => item!)
                .ToArray()
            : [];

    private static int? GetInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : null;

    private static bool? GetBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

    private static Guid? GetGuid(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            && Guid.TryParse(value.GetString(), out var id)
            ? id
            : null;

    private sealed record ChatMessage(string Key, bool IsUser, string Content);

    private sealed record AdminConfirmationPrompt(string ToolCallId, string Operation, string Summary);

    private sealed record FileWritePrompt(string ToolCallId, string Action, string FileName, string Summary);
}
