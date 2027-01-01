using DotNetCloud.Client.Android.ViewModels;

namespace DotNetCloud.Client.Android.Views;

/// <summary>
/// Full-screen plain-text editor — the lightweight alternative to the Collabora document editor
/// for text files. Loads the file through the Files REST API, edits it in a monospaced editor
/// (JetBrains Mono, whose zero is dotted so 0 and O can never be confused) and saves it back as
/// a new file version.
/// </summary>
public partial class TextEditorPage : ContentPage
{
    private readonly TextEditorViewModel _vm;

    /// <summary>Initializes a new <see cref="TextEditorPage"/>.</summary>
    public TextEditorPage(TextEditorViewModel vm)
    {
        InitializeComponent();
        BindingContext = _vm = vm;
    }

    private async void OnCloseClicked(object? sender, EventArgs e) => await CloseAsync();

    private async Task CloseAsync()
    {
        if (_vm.IsDirty)
        {
            var discard = await Shell.Current.DisplayAlertAsync(
                "Discard changes?",
                "You have unsaved changes. Discard them?",
                "Discard",
                "Keep editing");
            if (!discard)
                return;
        }

        await Shell.Current.GoToAsync("..");
    }

    /// <inheritdoc />
    protected override bool OnBackButtonPressed()
    {
        if (_vm.IsDirty)
        {
            _ = CloseAsync();
            return true;
        }

        return base.OnBackButtonPressed();
    }
}
