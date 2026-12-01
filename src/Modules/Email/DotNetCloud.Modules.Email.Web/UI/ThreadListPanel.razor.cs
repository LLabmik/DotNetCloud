using DotNetCloud.Modules.Email.Web.Services;

namespace DotNetCloud.Modules.Email.Web.UI;

/// <summary>Code-behind for the thread list.</summary>
public partial class ThreadListPanel : EmailPanelBase
{
    private IReadOnlyList<EmailThreadDto> SortedThreads =>
        [.. State.Threads.OrderByDescending(thread => thread.LastMessageAt ?? DateTime.MinValue)];
}
