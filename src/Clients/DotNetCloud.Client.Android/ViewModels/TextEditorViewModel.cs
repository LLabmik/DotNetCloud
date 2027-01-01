using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DotNetCloud.Client.Android.Auth;
using DotNetCloud.Client.Android.Files;
using DotNetCloud.Client.Android.Services;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Client.Android.ViewModels;

/// <summary>
/// ViewModel for the built-in plain-text editor — the lightweight alternative to Collabora when
/// it is not installed. Loads a file's text content through the Files REST API, tracks unsaved
/// changes, offers undo/redo, and saves the text back as a new file version.
/// </summary>
public sealed partial class TextEditorViewModel : ObservableObject, IQueryAttributable
{
    private readonly IFileRestClient _fileApi;
    private readonly IServerConnectionStore _serverStore;
    private readonly ISecureTokenStore _tokenStore;
    private readonly ILogger<TextEditorViewModel> _logger;
    private readonly TextEditHistory _history = new();

    private Guid _nodeId;
    private string _loadedContent = string.Empty;
    private bool _suppressHistory;

    /// <summary>Initializes a new <see cref="TextEditorViewModel"/>.</summary>
    public TextEditorViewModel(
        IFileRestClient fileApi,
        IServerConnectionStore serverStore,
        ISecureTokenStore tokenStore,
        ILogger<TextEditorViewModel> logger)
    {
        _fileApi = fileApi;
        _serverStore = serverStore;
        _tokenStore = tokenStore;
        _logger = logger;
    }

    /// <summary>File name shown in the page header.</summary>
    [ObservableProperty]
    private string _fileName = "Text file";

    /// <summary>The text being edited.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty), nameof(CanSave))]
    private string _content = string.Empty;

    /// <summary>True while the file content is being loaded.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private bool _isLoading = true;

    /// <summary>True while a save is in flight.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private bool _isSaving;

    /// <summary>Load/save error message, or <see langword="null"/> when there is none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowError))]
    private string? _errorMessage;

    /// <summary>Short status message shown in the header (for example "Saved").</summary>
    [ObservableProperty]
    private string? _statusMessage;

    /// <summary>True when the text has unsaved changes.</summary>
    public bool IsDirty => !string.Equals(Content, _loadedContent, StringComparison.Ordinal);

    /// <summary>True when the Save action is available.</summary>
    public bool CanSave => !IsLoading && !IsSaving && IsDirty;

    /// <summary>True when there is an undo step available.</summary>
    public bool CanUndo => _history.CanUndo;

    /// <summary>True when there is a redo step available.</summary>
    public bool CanRedo => _history.CanRedo;

    /// <summary>True when the load failed and the error overlay should show.</summary>
    public bool ShowError => !IsLoading && !string.IsNullOrEmpty(ErrorMessage);

    /// <inheritdoc />
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        // Query values arrive as strings: Shell's query system uses Convert.ChangeType, which cannot
        // handle Guid directly.
        if (query.TryGetValue("NodeId", out var nodeIdObj) && nodeIdObj is string nodeIdText &&
            Guid.TryParse(nodeIdText, out var nodeId))
        {
            _nodeId = nodeId;
        }

        if (query.TryGetValue("Name", out var nameObj) && nameObj is string name &&
            !string.IsNullOrWhiteSpace(name))
        {
            FileName = name;
        }

        MainThread.BeginInvokeOnMainThread(async () => await InitializeAsync(CancellationToken.None));
    }

    /// <summary>
    /// Sets the file the editor opens. Called before <see cref="InitializeCommand"/>; kept separate
    /// from <see cref="ApplyQueryAttributes"/> so the load path is drivable without a UI thread.
    /// </summary>
    /// <param name="nodeId">The file node id.</param>
    /// <param name="fileName">Optional display name.</param>
    public void Initialize(Guid nodeId, string? fileName)
    {
        _nodeId = nodeId;
        if (!string.IsNullOrWhiteSpace(fileName))
            FileName = fileName!;
    }

    /// <summary>Loads the file content (also the Retry action on the error overlay).</summary>
    [RelayCommand]
    private async Task InitializeAsync(CancellationToken ct)
    {
        if (_nodeId == Guid.Empty)
        {
            IsLoading = false;
            ErrorMessage = "This file could not be identified.";
            return;
        }

        IsLoading = true;
        ErrorMessage = null;
        StatusMessage = null;

        try
        {
            var (serverUrl, token) = await GetCredentialsAsync(ct);
            var text = await _fileApi.GetTextContentAsync(serverUrl, token, _nodeId, ct);

            _suppressHistory = true;
            Content = text ?? string.Empty;
            _suppressHistory = false;

            _loadedContent = Content;
            _history.Reset(Content);
            NotifyEditStateChanged();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Cancelled (navigated away): no error state.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load text file {NodeId}.", _nodeId);
            ErrorMessage = ApiExceptionHelper.GetUserFriendlyMessage(ex);
        }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(nameof(CanSave));
        }
    }

    /// <summary>Saves the current text back to the server as a new file version.</summary>
    [RelayCommand]
    private async Task SaveAsync(CancellationToken ct)
    {
        if (!CanSave)
            return;

        // Capture the text being saved BEFORE any await: anything typed while the PUT is in
        // flight must stay dirty (the server only receives the captured text).
        var content = Content;
        if (TextEditorLimits.IsTooLargeToSave(Encoding.UTF8.GetByteCount(content)))
        {
            ErrorMessage = TextEditorLimits.TooLargeToSaveMessage;
            return;
        }

        IsSaving = true;
        ErrorMessage = null;
        StatusMessage = null;

        try
        {
            var (serverUrl, token) = await GetCredentialsAsync(ct);
            await _fileApi.SaveTextContentAsync(serverUrl, token, _nodeId, content, ct);

            _loadedContent = content;
            StatusMessage = "Saved";
            NotifyEditStateChanged();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Cancelled: leave the dirty state as it is so nothing is lost silently.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save text file {NodeId}.", _nodeId);
            ErrorMessage = ApiExceptionHelper.GetUserFriendlyMessage(ex);
        }
        finally
        {
            IsSaving = false;
            OnPropertyChanged(nameof(CanSave));
        }
    }

    /// <summary>Undoes the last edit.</summary>
    [RelayCommand]
    private void Undo()
    {
        var previous = _history.Undo(Content);
        if (previous is null)
            return;

        ApplyHistoryState(previous);
    }

    /// <summary>Redoes the last undone edit.</summary>
    [RelayCommand]
    private void Redo()
    {
        var next = _history.Redo(Content);
        if (next is null)
            return;

        ApplyHistoryState(next);
    }

    /// <summary>Records an edit in the undo history (call after every text change).</summary>
    partial void OnContentChanged(string value)
    {
        if (_suppressHistory)
            return;

        if (_history.Record(value, DateTimeOffset.UtcNow))
            StatusMessage = null;

        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    private void ApplyHistoryState(string value)
    {
        _suppressHistory = true;
        Content = value;
        _suppressHistory = false;

        StatusMessage = null;
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    private void NotifyEditStateChanged()
    {
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    private async Task<(string ServerUrl, string Token)> GetCredentialsAsync(CancellationToken ct)
    {
        var connection = _serverStore.GetActive()
            ?? throw new InvalidOperationException("No active server connection.");
        var token = await _tokenStore.GetAccessTokenAsync(connection.ServerBaseUrl, ct)
            ?? throw new InvalidOperationException("No access token available.");
        return (connection.ServerBaseUrl, token);
    }
}
