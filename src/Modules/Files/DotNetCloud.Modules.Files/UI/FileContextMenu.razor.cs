using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace DotNetCloud.Modules.Files.UI;

/// <summary>
/// Code-behind for the file/folder context menu component.
/// </summary>
public partial class FileContextMenu : ComponentBase
{
    /// <summary>Whether the context menu is visible.</summary>
    [Parameter] public bool IsVisible { get; set; }

    /// <summary>X position in pixels (viewport coordinates).</summary>
    [Parameter] public double X { get; set; }

    /// <summary>Y position in pixels (viewport coordinates).</summary>
    [Parameter] public double Y { get; set; }

    /// <summary>ID of the target node.</summary>
    [Parameter] public Guid NodeId { get; set; }

    /// <summary>Type of the target node ("File" or "Folder").</summary>
    [Parameter] public string NodeType { get; set; } = "File";

    /// <summary>Whether the target node is read-only.</summary>
    [Parameter] public bool IsReadOnly { get; set; }

    /// <summary>
    /// Whether the target node is administrator-managed default content. Default content keeps
    /// Download/Copy/Share/Tag/Comment and Delete, but has no Rename/Move and a view-only history.
    /// </summary>
    [Parameter] public bool IsDefaultContent { get; set; }

    /// <summary>Raised when the user selects "Open".</summary>
    [Parameter] public EventCallback<Guid> OnOpen { get; set; }

    /// <summary>
    /// Whether the target file can be opened in the built-in plain-text editor (a text file the
    /// user can write to).
    /// </summary>
    [Parameter] public bool CanEdit { get; set; }

    /// <summary>Raised when the user selects "Edit" (open in the plain-text editor).</summary>
    [Parameter] public EventCallback<Guid> OnEdit { get; set; }

    /// <summary>Raised when the user selects "Rename".</summary>
    [Parameter] public EventCallback<Guid> OnRename { get; set; }

    /// <summary>Raised when the user selects "Move to…".</summary>
    [Parameter] public EventCallback<Guid> OnMove { get; set; }

    /// <summary>Raised when the user selects "Copy to…".</summary>
    [Parameter] public EventCallback<Guid> OnCopy { get; set; }

    /// <summary>Raised when the user selects "Share".</summary>
    [Parameter] public EventCallback<Guid> OnShare { get; set; }

    /// <summary>Raised when the user selects "Download".</summary>
    [Parameter] public EventCallback<Guid> OnDownload { get; set; }

    /// <summary>Raised when the user selects "Version History".</summary>
    [Parameter] public EventCallback<Guid> OnVersionHistory { get; set; }

    /// <summary>Raised when the user selects "Comments".</summary>
    [Parameter] public EventCallback<Guid> OnComments { get; set; }

    /// <summary>Raised when the user selects "Delete".</summary>
    [Parameter] public EventCallback<Guid> OnDelete { get; set; }

    /// <summary>Raised when the user selects "Tag".</summary>
    [Parameter] public EventCallback<Guid> OnTag { get; set; }

    /// <summary>Raised when the menu should be dismissed.</summary>
    [Parameter] public EventCallback OnDismiss { get; set; }

    private async Task HandleOpen() => await OnOpen.InvokeAsync(NodeId);
    private async Task HandleEdit() => await OnEdit.InvokeAsync(NodeId);
    private async Task HandleRename() => await OnRename.InvokeAsync(NodeId);
    private async Task HandleMove() => await OnMove.InvokeAsync(NodeId);
    private async Task HandleCopy() => await OnCopy.InvokeAsync(NodeId);
    private async Task HandleShare() => await OnShare.InvokeAsync(NodeId);
    private async Task HandleDownload() => await OnDownload.InvokeAsync(NodeId);
    private async Task HandleVersionHistory() => await OnVersionHistory.InvokeAsync(NodeId);
    private async Task HandleComments() => await OnComments.InvokeAsync(NodeId);
    private async Task HandleDelete() => await OnDelete.InvokeAsync(NodeId);
    private async Task HandleTag() => await OnTag.InvokeAsync(NodeId);

    /// <summary>Handles keyboard navigation within the menu.</summary>
    protected async Task HandleKeyDown(KeyboardEventArgs e)
    {
        if (e.Key == "Escape")
        {
            await OnDismiss.InvokeAsync();
        }
    }
}
