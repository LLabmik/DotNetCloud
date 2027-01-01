using DotNetCloud.Client.Android.Auth;
using DotNetCloud.Client.Android.Files;
using DotNetCloud.Client.Android.Services;
using DotNetCloud.Client.Android.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Client.Android.Tests.ViewModels;

/// <summary>
/// Covers the plain-text editor view model: load / dirty tracking / save / undo-redo.
/// </summary>
[TestClass]
public sealed class TextEditorViewModelTests
{
    private const string ServerUrl = "https://example.com:15443";
    private static readonly Guid NodeId = Guid.NewGuid();

    private Mock<IFileRestClient> _fileApi = null!;
    private Mock<IServerConnectionStore> _serverStore = null!;
    private Mock<ISecureTokenStore> _tokenStore = null!;
    private TextEditorViewModel _vm = null!;

    [TestInitialize]
    public void Setup()
    {
        _fileApi = new Mock<IFileRestClient>(MockBehavior.Strict);
        _serverStore = new Mock<IServerConnectionStore>(MockBehavior.Strict);
        _tokenStore = new Mock<ISecureTokenStore>(MockBehavior.Strict);

        var connection = new ServerConnection(ServerUrl, "Test Server", "test@test.com");
        _serverStore.Setup(x => x.GetActive()).Returns(connection);
        _tokenStore.Setup(x => x.GetAccessTokenAsync(ServerUrl, It.IsAny<CancellationToken>()))
            .ReturnsAsync("test-access-token");

        _vm = new TextEditorViewModel(
            _fileApi.Object,
            _serverStore.Object,
            _tokenStore.Object,
            NullLogger<TextEditorViewModel>.Instance);
    }

    [TestMethod]
    public void InitialState_IsLoadingWithoutError()
    {
        Assert.IsTrue(_vm.IsLoading);
        Assert.IsFalse(_vm.ShowError);
        Assert.IsFalse(_vm.IsDirty);
        Assert.IsFalse(_vm.CanSave);
        Assert.IsFalse(_vm.CanUndo);
        Assert.IsFalse(_vm.CanRedo);
    }

    [TestMethod]
    public async Task InitializeAsync_WithoutNodeId_ReportsAnError()
    {
        await _vm.InitializeCommand.ExecuteAsync(null);

        Assert.IsFalse(_vm.IsLoading);
        StringAssert.Contains(_vm.ErrorMessage, "could not be identified");
    }

    [TestMethod]
    public async Task InitializeAsync_LoadsContent_ClearsLoadingAndDirtyState()
    {
        _fileApi.Setup(x => x.GetTextContentAsync(ServerUrl, "test-access-token", NodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("hello world");
        _vm.Initialize(NodeId, "notes.txt");

        await _vm.InitializeCommand.ExecuteAsync(null);

        Assert.AreEqual("hello world", _vm.Content);
        Assert.AreEqual("notes.txt", _vm.FileName);
        Assert.IsFalse(_vm.IsLoading);
        Assert.IsFalse(_vm.IsDirty);
        Assert.IsFalse(_vm.CanSave);
        Assert.IsNull(_vm.ErrorMessage);
    }

    [TestMethod]
    public async Task InitializeAsync_ApiFailure_ShowsTheError()
    {
        _fileApi.Setup(x => x.GetTextContentAsync(ServerUrl, "test-access-token", NodeId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("boom"));
        _vm.Initialize(NodeId, "notes.txt");

        await _vm.InitializeCommand.ExecuteAsync(null);

        Assert.IsFalse(_vm.IsLoading);
        Assert.IsTrue(_vm.ShowError);
        Assert.IsFalse(string.IsNullOrWhiteSpace(_vm.ErrorMessage));
    }

    [TestMethod]
    public async Task ContentChange_MarksDirtyAndEnablesSaveAndUndo()
    {
        _fileApi.Setup(x => x.GetTextContentAsync(ServerUrl, "test-access-token", NodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("hello");
        _vm.Initialize(NodeId, "notes.txt");
        await _vm.InitializeCommand.ExecuteAsync(null);

        _vm.Content = "hello world";

        Assert.IsTrue(_vm.IsDirty);
        Assert.IsTrue(_vm.CanSave);
        Assert.IsTrue(_vm.CanUndo);
    }

    [TestMethod]
    public async Task SaveAsync_SavesTheContentAndClearsDirtyState()
    {
        _fileApi.Setup(x => x.GetTextContentAsync(ServerUrl, "test-access-token", NodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("hello");
        _fileApi.Setup(x => x.SaveTextContentAsync(ServerUrl, "test-access-token", NodeId, "hello world", It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _vm.Initialize(NodeId, "notes.txt");
        await _vm.InitializeCommand.ExecuteAsync(null);
        _vm.Content = "hello world";

        await _vm.SaveCommand.ExecuteAsync(null);

        Assert.IsFalse(_vm.IsDirty);
        Assert.AreEqual("Saved", _vm.StatusMessage);
        Assert.IsFalse(_vm.IsSaving);
        _fileApi.Verify(
            x => x.SaveTextContentAsync(ServerUrl, "test-access-token", NodeId, "hello world", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task SaveAsync_WhenNotDirty_DoesNotCallTheApi()
    {
        _fileApi.Setup(x => x.GetTextContentAsync(ServerUrl, "test-access-token", NodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("hello");
        _vm.Initialize(NodeId, "notes.txt");
        await _vm.InitializeCommand.ExecuteAsync(null);

        await _vm.SaveCommand.ExecuteAsync(null);

        _fileApi.Verify(
            x => x.SaveTextContentAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task SaveAsync_ContentEditedDuringSave_KeepsNewerTextDirty()
    {
        _fileApi.Setup(x => x.GetTextContentAsync(ServerUrl, "test-access-token", NodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("hello");
        _fileApi.Setup(x => x.SaveTextContentAsync(ServerUrl, "test-access-token", NodeId, "hello world", It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                // The user keeps typing while the PUT is in flight: the server only receives the
                // text captured when the save started, so the newer text must stay unsaved.
                _vm.Content = "hello world, edited during save";
                return Task.CompletedTask;
            });
        _vm.Initialize(NodeId, "notes.txt");
        await _vm.InitializeCommand.ExecuteAsync(null);
        _vm.Content = "hello world";

        await _vm.SaveCommand.ExecuteAsync(null);

        Assert.AreEqual("Saved", _vm.StatusMessage);
        Assert.IsTrue(_vm.IsDirty, "Text typed during the save must stay dirty.");
        Assert.IsTrue(_vm.CanSave);
    }

    [TestMethod]
    public async Task SaveAsync_ApiFailure_KeepsDirtyStateAndShowsTheError()
    {
        _fileApi.Setup(x => x.GetTextContentAsync(ServerUrl, "test-access-token", NodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("hello");
        _fileApi.Setup(x => x.SaveTextContentAsync(ServerUrl, "test-access-token", NodeId, "hello world", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("boom"));
        _vm.Initialize(NodeId, "notes.txt");
        await _vm.InitializeCommand.ExecuteAsync(null);
        _vm.Content = "hello world";

        await _vm.SaveCommand.ExecuteAsync(null);

        Assert.IsTrue(_vm.IsDirty);
        Assert.IsTrue(_vm.ShowError);
        Assert.IsFalse(_vm.IsSaving);
    }

    [TestMethod]
    public async Task Undo_RestoresTheLoadedText_AndRedoReappliesTheEdit()
    {
        _fileApi.Setup(x => x.GetTextContentAsync(ServerUrl, "test-access-token", NodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("hello");
        _vm.Initialize(NodeId, "notes.txt");
        await _vm.InitializeCommand.ExecuteAsync(null);
        _vm.Content = "hello world";

        _vm.UndoCommand.Execute(null);

        Assert.AreEqual("hello", _vm.Content);
        Assert.IsFalse(_vm.IsDirty);
        Assert.IsTrue(_vm.CanRedo);

        _vm.RedoCommand.Execute(null);

        Assert.AreEqual("hello world", _vm.Content);
        Assert.IsTrue(_vm.IsDirty);
    }
}
