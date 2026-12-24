using System.Text;
using System.Text.Json;
using DotNetCloud.UI.Shared.Components.Dialogs;
using DotNetCloud.UI.Shared.Services;
using DotNetCloud.UI.Web.Client.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using static Microsoft.AspNetCore.Components.Web.RenderMode;

namespace DotNetCloud.UI.Web.Client.Pages.Admin;

/// <summary>Code-behind for the <see cref="Cli"/> component (dncc — DotNetCloud Command Console).</summary>
public partial class Cli : ComponentBase, IAsyncDisposable
{
    private const int MaxConsoleChars = 200_000;
    private const string TrimmedMarker = "[earlier output trimmed]\n";

    private static readonly JsonSerializerOptions StreamJsonOptions = new(JsonSerializerDefaults.Web);

    [Inject] private DotNetCloudApiClient Api { get; set; } = default!;
    [Inject] private AdminCliStreamClient Stream { get; set; } = default!;
    [Inject] private ToastService Toast { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;

    private readonly CancellationTokenSource _cts = new();
    private readonly List<AdminCliSegmentDto> _output = [];
    private readonly StringBuilder _partialLine = new();

    private AdminCliCatalogDto? _catalog;
    private List<AdminCliHistoryEntryDto> _history = [];
    private AdminCliSessionSummaryDto? _session;
    private DncConfirmDialog? _confirmDialog;
    private ElementReference _terminalElement;
    private ElementReference _commandInput;

    private string _input = string.Empty;
    private string _search = string.Empty;
    private readonly List<string> _pendingStreamPayloads = [];
    private string _historyDraft = string.Empty;
    private int _historyIndex = -1;
    private bool _streamFlushScheduled;
    private bool _browserCollapsed;
    private string _state = "idle";
    private bool _loading = true;
    private bool _sending;
    private bool _maskInput;
    private bool _disposed;
    private bool _reconnecting;
    private int _outputCharCount;
    private long _lastSeq;

    private bool IsRunning => _session is not null && _state is not "exited" && _state is not "idle";

    private string? LastCommandText => _session?.CommandLine ?? _history.FirstOrDefault()?.CommandLine;

    private void ToggleBrowser() => _browserCollapsed = !_browserCollapsed;

    private string StateLabel => _state switch
    {
        "running" => "Running",
        "waiting" => "Waiting for input",
        "exited" => "Exited",
        "disconnected" => "Disconnected",
        _ => "Ready"
    };

    private string InputPlaceholder => IsRunning
        ? "Type input for the running command and press Enter..."
        : "Type a command (empty Enter lists commands, help <command> explains)";

    private IEnumerable<IGrouping<string, AdminCliCommandDto>> FilteredCommands
    {
        get
        {
            if (_catalog is null)
            {
                return [];
            }

            var filter = _search.Trim();
            IEnumerable<AdminCliCommandDto> commands = _catalog.Commands;
            if (filter.Length > 0)
            {
                commands = commands.Where(c =>
                    c.Path.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    || c.Description.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    || c.Category.Contains(filter, StringComparison.OrdinalIgnoreCase));
            }

            return commands
                .GroupBy(c => c.Category)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
        }
    }

    protected override async Task OnInitializedAsync()
    {
        Stream.ReceivedBatch += OnStreamBatch;
        Stream.Failed += OnStreamFailed;
        Stream.Completed += OnStreamCompleted;

        await LoadCatalogAsync();
        if (_catalog is { Enabled: true, Available: true })
        {
            await LoadHistoryAsync();
            await TryReattachAsync();
        }
    }

    private async Task RefreshCatalogAsync()
    {
        await LoadCatalogAsync();
        if (_catalog is { Enabled: true, Available: true })
        {
            await LoadHistoryAsync();
        }
    }

    private async Task LoadCatalogAsync()
    {
        _loading = true;
        try
        {
            var result = await Api.GetAdminCliCatalogAsync(_cts.Token);
            if (result.Success && result.Data is not null)
            {
                _catalog = result.Data;
            }
            else if (result.ErrorCode == "DISABLED")
            {
                _catalog = new AdminCliCatalogDto
                {
                    Enabled = false,
                    Available = false,
                    Reason = result.ErrorMessage
                };
            }
            else
            {
                Toast.ShowError(result.ErrorMessage ?? "Failed to load the dncc command catalog.");
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            // Disposed.
        }
        catch
        {
            Toast.ShowError("Failed to load the dncc command catalog.");
        }
        finally
        {
            _loading = false;
        }
    }

    private async Task LoadHistoryAsync()
    {
        try
        {
            var result = await Api.GetAdminCliHistoryAsync(_cts.Token);
            if (result.Success && result.Data is not null)
            {
                _history = result.Data;
                _historyIndex = -1;
                _historyDraft = string.Empty;
                StateHasChanged();
            }
        }
        catch
        {
            // Best effort.
        }
    }

    private async Task TryReattachAsync()
    {
        try
        {
            var current = await Api.GetCurrentAdminCliSessionAsync(_cts.Token);
            if (!current.Success || current.Data is null)
            {
                return;
            }

            _session = current.Data;
            _state = current.Data.State;
            _lastSeq = 0;
            ClearOutputInternal();
            AppendSegment($"[reattached: {current.Data.CommandLine}]\n", "cli-system");
            await StartStreamAsync(current.Data.SessionId, 0);
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            // Disposed.
        }
        catch
        {
            // Best effort.
        }
    }

    private void OnInputChanged(ChangeEventArgs args)
    {
        _input = args.Value?.ToString() ?? string.Empty;
    }

    private async Task SetInputAsync(string value)
    {
        _input = value;
        try
        {
            await JS.InvokeVoidAsync("dncAdminCliStream.setInputValue", _commandInput, value);
        }
        catch
        {
            // JS interop unavailable (disposed).
        }
    }

    private async Task OnInputKeyDown(KeyboardEventArgs args)
    {
        if (args.Key == "Enter" && !args.Repeat)
        {
            await SubmitAsync();
        }
        else if (!IsRunning && !args.Repeat && args.Key == "ArrowUp")
        {
            await CycleHistoryAsync(older: true);
        }
        else if (!IsRunning && !args.Repeat && args.Key == "ArrowDown")
        {
            await CycleHistoryAsync(older: false);
        }
    }

    private async Task CycleHistoryAsync(bool older)
    {
        if (_history.Count == 0)
        {
            return;
        }

        if (older)
        {
            if (_historyIndex < 0)
            {
                _historyDraft = _input;
                _historyIndex = 0;
            }
            else if (_historyIndex < _history.Count - 1)
            {
                _historyIndex++;
            }
        }
        else
        {
            if (_historyIndex < 0)
            {
                return;
            }

            _historyIndex--;
        }

        await SetInputAsync(_historyIndex < 0
            ? _historyDraft
            : _history[_historyIndex].CommandLine);
    }

    private async Task SubmitAsync()
    {
        if (_sending || _disposed)
        {
            return;
        }

        if (IsRunning && _session is not null)
        {
            await SendInputAsync();
            return;
        }

        var command = _input.Trim();
        _historyIndex = -1;
        _historyDraft = string.Empty;
        if (command.Length == 0)
        {
            AppendSegment(CommandListText(), "cli-help");
            await SetInputAsync(string.Empty);
            await ScrollToBottomAsync();
            return;
        }

        if (command.Equals("help", StringComparison.OrdinalIgnoreCase))
        {
            AppendSegment(CommandListText(), "cli-help");
            await SetInputAsync(string.Empty);
            await ScrollToBottomAsync();
            return;
        }

        if (command.StartsWith("help ", StringComparison.OrdinalIgnoreCase))
        {
            ShowHelp(command[5..].Trim());
            await SetInputAsync(string.Empty);
            await ScrollToBottomAsync();
            return;
        }

        var helpFlagIndex = command.IndexOf(" --help", StringComparison.OrdinalIgnoreCase);
        if (helpFlagIndex < 0)
        {
            helpFlagIndex = command.IndexOf(" -h", StringComparison.OrdinalIgnoreCase);
        }

        if (helpFlagIndex > 0)
        {
            ShowHelp(command[..helpFlagIndex].Trim());
            await SetInputAsync(string.Empty);
            await ScrollToBottomAsync();
            return;
        }

        await StartCommandAsync(command);
    }

    private async Task StartCommandAsync(string command)
    {
        string? confirmToken = null;
        var definition = MatchCatalogCommand(command);
        if (definition is not null && definition.Risk == AdminCliCommandRiskText.Destructive)
        {
            if (_confirmDialog is null)
            {
                return;
            }

            var confirmed = await _confirmDialog.ShowAsync(
                $"Run destructive command?\n\n{definition.Usage}\n\n{definition.Description}",
                "Confirm destructive command");
            if (!confirmed)
            {
                return;
            }

            var confirm = await Api.RequestAdminCliConfirmAsync(command, _cts.Token);
            if (!confirm.Success || confirm.Data is null)
            {
                Toast.ShowError(confirm.ErrorMessage ?? "Could not obtain confirmation token.");
                return;
            }

            confirmToken = confirm.Data.Token;
        }

        _sending = true;
        try
        {
            await Stream.StopAsync();
            var result = await Api.StartAdminCliSessionAsync(command, confirmToken, _cts.Token);
            if (!result.Success || result.Data is null)
            {
                Toast.ShowError(result.ErrorMessage ?? "The command could not be started.");
                return;
            }

            _session = result.Data;
            _state = result.Data.State;
            _lastSeq = 0;
            await SetInputAsync(string.Empty);
            _maskInput = false;
            _partialLine.Clear();
            ClearOutputInternal();
            AppendSegment($"dncc > {command}\n", "cli-input-echo");
            await StartStreamAsync(result.Data.SessionId, 0);
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            // Disposed.
        }
        catch
        {
            Toast.ShowError("The command could not be started.");
        }
        finally
        {
            _sending = false;
        }
    }

    private async Task SendInputAsync()
    {
        if (_session is null)
        {
            return;
        }

        var text = _input;
        _sending = true;
        try
        {
            var result = await Api.SendAdminCliInputAsync(_session.SessionId, text, _cts.Token);
            if (!result.Success)
            {
                Toast.ShowError(result.ErrorMessage ?? "Input could not be sent.");
                return;
            }

            var echo = _maskInput ? new string('•', text.Length) : text;
            AppendSegment($"> {echo}\n", "cli-input-echo");
            await SetInputAsync(string.Empty);
            _maskInput = false;
            _state = "running";
            await ScrollToBottomAsync();
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            // Disposed.
        }
        catch
        {
            Toast.ShowError("Input could not be sent.");
        }
        finally
        {
            _sending = false;
        }
    }

    private async Task CancelAsync()
    {
        if (_session is null)
        {
            return;
        }

        try
        {
            var result = await Api.CancelAdminCliSessionAsync(_session.SessionId, _cts.Token);
            if (!result.Success)
            {
                Toast.ShowError(result.ErrorMessage ?? "Cancel failed.");
                return;
            }

            _state = "running";
            AppendSegment("[cancellation requested...]\n", "cli-system");
        }
        catch
        {
            Toast.ShowError("Cancel failed.");
        }
    }

    private void ClearConsole()
    {
        ClearOutputInternal();
        _maskInput = false;
        _partialLine.Clear();
    }

    private async Task ClearHistoryAsync()
    {
        try
        {
            var result = await Api.ClearAdminCliHistoryAsync(_cts.Token);
            if (result.Success)
            {
                _history = [];
                _historyIndex = -1;
                _historyDraft = string.Empty;
            }
            else
            {
                Toast.ShowError(result.ErrorMessage ?? "History could not be cleared.");
            }
        }
        catch
        {
            Toast.ShowError("History could not be cleared.");
        }
    }

    private async Task ReuseHistoryAsync(AdminCliHistoryEntryDto entry)
    {
        _historyIndex = -1;
        _historyDraft = string.Empty;
        await SetInputAsync(entry.CommandLine);
    }

    private async Task FillCommandAsync(AdminCliCommandDto command)
    {
        await SetInputAsync(command.Arguments.Any(a => a.Required)
            ? command.Path + " "
            : command.Path);
    }

    private async Task<bool> StartStreamAsync(Guid sessionId, long afterSeq)
    {
        try
        {
            await Stream.StartAsync(sessionId, afterSeq);
            return true;
        }
        catch (JSException)
        {
            return false;
        }
        catch (JSDisconnectedException)
        {
            return false;
        }
    }

    private void OnStreamBatch(IReadOnlyList<string> payloads)
    {
        lock (_pendingStreamPayloads)
        {
            _pendingStreamPayloads.AddRange(payloads);
            if (_streamFlushScheduled)
            {
                return;
            }

            _streamFlushScheduled = true;
        }

        _ = InvokeAsync(FlushStreamPayloadsAsync);
    }

    private async Task FlushStreamPayloadsAsync()
    {
        while (true)
        {
            List<string> batch;
            lock (_pendingStreamPayloads)
            {
                if (_disposed || _pendingStreamPayloads.Count == 0)
                {
                    _pendingStreamPayloads.Clear();
                    _streamFlushScheduled = false;
                    return;
                }

                batch = [.. _pendingStreamPayloads];
                _pendingStreamPayloads.Clear();
            }

            foreach (var payload in batch)
            {
                HandleStreamPayload(payload);
            }

            StateHasChanged();
            _ = ScrollToBottomAsync();
            await Task.Delay(50);
        }
    }

    private void HandleStreamPayload(string payload)
    {
        AdminCliStreamEventDto? evt;
        try
        {
            evt = JsonSerializer.Deserialize<AdminCliStreamEventDto>(payload, StreamJsonOptions);
        }
        catch (JsonException)
        {
            return;
        }

        if (evt is null)
        {
            return;
        }

        if (evt.Seq > _lastSeq)
        {
            _lastSeq = evt.Seq;
        }

        switch (evt.Type)
        {
            case "output":
                if (evt.Segments is { Count: > 0 } segments)
                {
                    foreach (var segment in segments)
                    {
                        AppendSegment(segment.Text, segment.Css);
                        TrackPartialLine(segment.Text);
                    }
                }

                break;

            case "status":
                if (!string.IsNullOrEmpty(evt.State))
                {
                    _state = evt.State;
                }

                break;

            case "exited":
                _state = "exited";
                _maskInput = false;
                if (_session is not null)
                {
                    _session.State = "exited";
                    _session.ExitCode = evt.ExitCode;
                    _session.DurationMs = evt.DurationMs;
                    _session.LastSeq = Math.Max(_session.LastSeq, _lastSeq);
                }

                AppendSegment(
                    $"\n[process exited with code {evt.ExitCode} — {evt.Status}]\n",
                    "cli-system");
                _ = LoadHistoryAsync();
                break;
        }
    }

    private void OnStreamFailed(int status)
    {
        _ = InvokeAsync(async () =>
        {
            if (_disposed)
            {
                return;
            }

            if (status is 401 or 403 or 404)
            {
                _state = "disconnected";
                AppendSegment($"[stream ended: HTTP {status}]\n", "cli-system");
                StateHasChanged();
                return;
            }

            ScheduleReconnect();
            StateHasChanged();
            await Task.CompletedTask;
        });
    }

    private void OnStreamCompleted()
    {
        _ = InvokeAsync(() =>
        {
            if (_disposed)
            {
                return;
            }

            if (_state != "exited")
            {
                ScheduleReconnect();
            }

            StateHasChanged();
        });
    }

    private void ScheduleReconnect()
    {
        if (_reconnecting || _disposed || _session is null)
        {
            return;
        }

        _reconnecting = true;
        _ = Task.Run(async () =>
        {
            try
            {
                var announced = false;
                while (!_disposed && _session is not null && !_cts.IsCancellationRequested)
                {
                    await Task.Delay(1000, _cts.Token);

                    AdminCliApiResult<AdminCliSessionSummaryDto?> current;
                    try
                    {
                        current = await Api.GetCurrentAdminCliSessionAsync(_cts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    catch
                    {
                        current = AdminCliApiResult<AdminCliSessionSummaryDto?>.Fail(null, null);
                    }

                    var done = false;
                    await InvokeAsync(async () =>
                    {
                        if (_disposed || _session is null)
                        {
                            done = true;
                            return;
                        }

                        if (current.Success)
                        {
                            if (current.Data is not null && current.Data.SessionId == _session.SessionId)
                            {
                                _session = current.Data;
                                _state = current.Data.State;
                                if (current.Data.State == "exited" && _lastSeq >= current.Data.LastSeq)
                                {
                                    done = true;
                                }
                                else
                                {
                                    done = await StartStreamAsync(current.Data.SessionId, _lastSeq);
                                    if (!done)
                                    {
                                        _state = "disconnected";
                                    }
                                }
                            }
                            else
                            {
                                _session = null;
                                _state = "idle";
                                _lastSeq = 0;
                                AppendSegment("[session ended — the server no longer has this session]\n", "cli-system");
                                done = true;
                            }
                        }
                        else if (!announced)
                        {
                            announced = true;
                            _state = "disconnected";
                            AppendSegment("[stream disconnected — command may still be running; retrying...]\n", "cli-system");
                        }

                        StateHasChanged();
                    });

                    if (done)
                    {
                        return;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Disposed.
            }
            catch
            {
                // Loop ends; the next stream failure/completion starts a new attempt.
            }
            finally
            {
                _reconnecting = false;
            }
        });
    }

    private void TrackPartialLine(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        foreach (var c in text)
        {
            if (c == '\n' || c == '\r')
            {
                _partialLine.Clear();
            }
            else if (_partialLine.Length < 512)
            {
                _partialLine.Append(c);
            }
        }

        var line = _partialLine.ToString();
        _maskInput = line.Contains("password", StringComparison.OrdinalIgnoreCase);
    }

    private void AppendSegment(string? text, string? css = null)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        _output.Add(new AdminCliSegmentDto { Text = text, Css = css });
        _outputCharCount += text.Length;

        var trimmed = false;
        while (_outputCharCount > MaxConsoleChars && _output.Count > 2)
        {
            _outputCharCount -= _output[0].Text.Length;
            _output.RemoveAt(0);
            trimmed = true;
        }

        if (trimmed && (_output.Count == 0 || _output[0].Text != TrimmedMarker))
        {
            _output.Insert(0, new AdminCliSegmentDto { Text = TrimmedMarker, Css = "cli-system" });
            _outputCharCount += TrimmedMarker.Length;
        }
    }

    private void ClearOutputInternal()
    {
        _output.Clear();
        _outputCharCount = 0;
    }

    private async Task ScrollToBottomAsync()
    {
        try
        {
            await JS.InvokeVoidAsync("dncAdminCliStream.scrollToBottom", _terminalElement);
        }
        catch
        {
            // JS interop may not be ready yet.
        }
    }

    private string CommandListText()
    {
        if (_catalog is null || _catalog.Commands.Count == 0)
        {
            return "No commands are available.\n";
        }

        var builder = new StringBuilder();
        builder.Append("Available commands (type 'help <command>' for details):\n");
        foreach (var group in _catalog.Commands.GroupBy(c => c.Category).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            builder.Append('\n').Append(group.Key).Append(":\n");
            foreach (var cmd in group.OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase))
            {
                builder.Append("  ").Append(cmd.Path.PadRight(38)).Append(' ').Append(cmd.Description);
                builder.Append(" [").Append(cmd.Risk).Append("]\n");
            }
        }

        return builder.ToString();
    }

    private void ShowHelp(string topic)
    {
        var definition = MatchCatalogCommand(topic);
        if (definition is null)
        {
            AppendSegment($"No help available for '{topic}'. Type 'help' to list commands.\n", "cli-help");
            return;
        }

        var builder = new StringBuilder();
        builder.Append(definition.Path).Append(" — ").Append(definition.Description).Append('\n');
        builder.Append("Usage: ").Append(definition.Usage).Append('\n');
        builder.Append("Category: ").Append(definition.Category).Append(" · Risk: ").Append(definition.Risk);
        if (definition.Interactive)
        {
            builder.Append(" · Interactive");
        }

        builder.Append('\n');

        if (definition.Arguments.Count > 0)
        {
            builder.Append("\nArguments:\n");
            foreach (var arg in definition.Arguments)
            {
                builder.Append("  ").Append(arg.Name);
                if (arg.Required)
                {
                    builder.Append(" (required)");
                }

                builder.Append(" — ").Append(arg.Description);
                if (arg.IsPath)
                {
                    builder.Append(" [path within allowed roots]");
                }

                if (arg.AllowedValues.Count > 0)
                {
                    builder.Append(" [").Append(string.Join(", ", arg.AllowedValues)).Append(']');
                }

                builder.Append('\n');
            }
        }

        if (definition.Options.Count > 0)
        {
            builder.Append("\nOptions:\n");
            foreach (var opt in definition.Options)
            {
                builder.Append("  ").Append(opt.Display.PadRight(26)).Append(' ').Append(opt.Description);
                if (opt.AllowedValues.Count > 0)
                {
                    builder.Append(" [").Append(string.Join(", ", opt.AllowedValues)).Append(']');
                }

                if (opt.IsPath)
                {
                    builder.Append(" [path]");
                }

                builder.Append('\n');
            }
        }

        if (definition.Examples.Count > 0)
        {
            builder.Append("\nExamples:\n");
            foreach (var example in definition.Examples)
            {
                builder.Append("  ").Append(example).Append('\n');
            }
        }

        AppendSegment(builder.ToString(), "cli-help");
    }

    private AdminCliCommandDto? MatchCatalogCommand(string commandLine)
    {
        if (_catalog is null || string.IsNullOrWhiteSpace(commandLine))
        {
            return null;
        }

        var tokens = commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        AdminCliCommandDto? best = null;
        var bestCount = 0;
        foreach (var candidate in _catalog.Commands)
        {
            if (candidate.Tokens.Count > tokens.Length || candidate.Tokens.Count <= bestCount)
            {
                continue;
            }

            var matches = true;
            for (var i = 0; i < candidate.Tokens.Count; i++)
            {
                if (!string.Equals(candidate.Tokens[i], tokens[i], StringComparison.OrdinalIgnoreCase))
                {
                    matches = false;
                    break;
                }
            }

            if (matches)
            {
                best = candidate;
                bestCount = candidate.Tokens.Count;
            }
        }

        return best;
    }

    private static string RiskClass(string risk) => risk switch
    {
        "Destructive" => "risk-destructive",
        "Mutating" => "risk-mutating",
        _ => "risk-readonly"
    };

    /// <summary>Risk label values mirrored from the server catalog.</summary>
    private static class AdminCliCommandRiskText
    {
        public const string Destructive = "Destructive";
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stream.ReceivedBatch -= OnStreamBatch;
        Stream.Failed -= OnStreamFailed;
        Stream.Completed -= OnStreamCompleted;
        _cts.Cancel();
        try
        {
            await Stream.StopAsync();
        }
        catch
        {
            // Ignore.
        }

        _cts.Dispose();
    }
}
