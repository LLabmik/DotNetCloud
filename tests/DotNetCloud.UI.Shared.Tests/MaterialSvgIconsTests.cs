using System.Text.RegularExpressions;
using DotNetCloud.UI.Shared.Components.DataDisplay;
using DotNetCloud.UI.Shared.Services;

namespace DotNetCloud.UI.Shared.Tests;

/// <summary>
/// Unit tests for <see cref="MaterialSvgIcons"/>.
/// </summary>
[TestClass]
public class MaterialSvgIconsTests
{
    /// <summary>
    /// Icons referenced by the sidebar "open in new tab" affordance and the
    /// client download pages (Desktop Sync, Browser Extension, Android).
    /// If one of these is missing its SVG path, the <see cref="MaterialIcon"/>
    /// component falls back to plain text, so each must resolve to real path data.
    /// </summary>
    [TestMethod]
    [DataRow("open_in_new")]
    [DataRow("download")]
    [DataRow("sync")]
    [DataRow("computer")]
    [DataRow("cloud")]
    [DataRow("folder")]
    [DataRow("favorite")]
    [DataRow("info")]
    [DataRow("extension")]
    [DataRow("smartphone")]
    [DataRow("chat")]
    [DataRow("description")]
    [DataRow("lock")]
    [DataRow("shield")]
    public void GetPath_IconUsedBySidebarOrClientPages_ReturnsPathData(string icon)
    {
        Assert.IsTrue(MaterialSvgIcons.HasPath(icon), $"Icon '{icon}' has no SVG path and would render as text.");
        var path = MaterialSvgIcons.GetPath(icon);
        Assert.IsNotNull(path, $"Icon '{icon}' returned a null path.");
        Assert.IsTrue(path!.Length > 10, $"Icon '{icon}' path data is unexpectedly short.");
    }

    /// <summary>
    /// Icons used by the global music playbar's transport, star and extras controls. A missing
    /// path renders the raw icon name as text inside the playbar button (e.g. the word
    /// "repeat"), which is exactly what the MaterialIcon fallback must never do.
    /// </summary>
    [TestMethod]
    [DataRow("shuffle")]
    [DataRow("skip_previous")]
    [DataRow("play_arrow")]
    [DataRow("pause")]
    [DataRow("skip_next")]
    [DataRow("repeat")]
    [DataRow("repeat_one")]
    [DataRow("queue_music")]
    [DataRow("graphic_eq")]
    [DataRow("volume_up")]
    [DataRow("volume_down")]
    [DataRow("volume_off")]
    [DataRow("close")]
    [DataRow("star")]
    [DataRow("star_border")]
    public void GetPath_IconUsedByMusicPlaybar_ReturnsPathData(string icon)
    {
        Assert.IsTrue(MaterialSvgIcons.HasPath(icon), $"Icon '{icon}' has no SVG path and would render as text.");
        var path = MaterialSvgIcons.GetPath(icon);
        Assert.IsNotNull(path, $"Icon '{icon}' returned a null path.");
        Assert.IsTrue(path!.Length > 10, $"Icon '{icon}' path data is unexpectedly short.");
    }

    /// <summary>
    /// Icons referenced by the admin navigation menu entries that render through
    /// <see cref="MaterialIcon"/>. A missing path falls back to plain text, which shows the raw
    /// icon name in the sidebar instead of a glyph.
    /// </summary>
    [TestMethod]
    [DataRow("chat")]
    [DataRow("edit_note")]
    [DataRow("history")]
    [DataRow("speed")]
    [DataRow("forward_to_inbox")]
    public void GetPath_IconUsedByAdminNav_ReturnsPathData(string icon)
    {
        Assert.IsTrue(MaterialSvgIcons.HasPath(icon), $"Icon '{icon}' has no SVG path and would render as text.");
        var path = MaterialSvgIcons.GetPath(icon);
        Assert.IsNotNull(path, $"Icon '{icon}' returned a null path.");
        Assert.IsTrue(path!.Length > 10, $"Icon '{icon}' path data is unexpectedly short.");
    }

    /// <summary>
    /// Icons referenced by the admin System page stat cards and status strip.
    /// </summary>
    [TestMethod]
    [DataRow("speed")]
    [DataRow("memory")]
    [DataRow("swap_vert")]
    [DataRow("group")]
    [DataRow("schedule")]
    [DataRow("warning")]
    public void GetPath_IconUsedByAdminSystemPage_ReturnsPathData(string icon)
    {
        Assert.IsTrue(MaterialSvgIcons.HasPath(icon), $"Icon '{icon}' has no SVG path and would render as text.");
        var path = MaterialSvgIcons.GetPath(icon);
        Assert.IsNotNull(path, $"Icon '{icon}' returned a null path.");
        Assert.IsTrue(path!.Length > 10, $"Icon '{icon}' path data is unexpectedly short.");
    }

    /// <summary>
    /// Icons referenced by the Files module browser, image gallery view, and
    /// full-screen preview (including slideshow and delete controls). Missing
    /// paths fall back to plain text, which overlaps the button label.
    /// </summary>
    [TestMethod]
    [DataRow("view_list")]
    [DataRow("grid_view")]
    [DataRow("photo_library")]
    [DataRow("slideshow")]
    [DataRow("image")]
    [DataRow("delete")]
    [DataRow("play_arrow")]
    [DataRow("pause")]
    [DataRow("chat_bubble")]
    [DataRow("close")]
    [DataRow("refresh")]
    public void GetPath_IconUsedByFilesBrowserOrGallery_ReturnsPathData(string icon)
    {
        Assert.IsTrue(MaterialSvgIcons.HasPath(icon), $"Icon '{icon}' has no SVG path and would render as text.");
        var path = MaterialSvgIcons.GetPath(icon);
        Assert.IsNotNull(path, $"Icon '{icon}' returned a null path.");
        Assert.IsTrue(path!.Length > 10, $"Icon '{icon}' path data is unexpectedly short.");
    }

    /// <summary>
    /// Icons referenced by the admin broadcast page, the admin navigation entry, and
    /// the broadcast modal dialog (severity icon plus its dismiss control).
    /// </summary>
    [TestMethod]
    [DataRow("campaign")]
    [DataRow("info")]
    [DataRow("warning")]
    [DataRow("error")]
    [DataRow("close")]
    [DataRow("delete")]
    [DataRow("send")]
    [DataRow("schedule")]
    public void GetPath_IconUsedByAdminBroadcast_ReturnsPathData(string icon)
    {
        Assert.IsTrue(MaterialSvgIcons.HasPath(icon), $"Icon '{icon}' has no SVG path and would render as text.");
        var path = MaterialSvgIcons.GetPath(icon);
        Assert.IsNotNull(path, $"Icon '{icon}' returned a null path.");
        Assert.IsTrue(path!.Length > 10, $"Icon '{icon}' path data is unexpectedly short.");
    }

    /// <summary>
    /// Icons referenced by the Home-page widget customizer: the toolbar toggle, the drag
    /// handle, the panel dismiss control, and the keyboard reorder arrows. A missing path
    /// would render the raw icon name as text over the control.
    /// </summary>
    [TestMethod]
    [DataRow("tune")]
    [DataRow("drag_indicator")]
    [DataRow("close")]
    [DataRow("expand_less")]
    [DataRow("expand_more")]
    public void GetPath_IconUsedByHomeWidgetCustomizer_ReturnsPathData(string icon)
    {
        Assert.IsTrue(MaterialSvgIcons.HasPath(icon), $"Icon '{icon}' has no SVG path and would render as text.");
        var path = MaterialSvgIcons.GetPath(icon);
        Assert.IsNotNull(path, $"Icon '{icon}' returned a null path.");
        Assert.IsTrue(path!.Length > 10, $"Icon '{icon}' path data is unexpectedly short.");
    }

    /// <summary>
    /// Every icon the Home-page widget cards render, resolved through the module-to-icon
    /// mapping rather than a hand-copied list, so adding a module mapping without adding its
    /// icon path fails here instead of silently rendering as text.
    /// </summary>
    [TestMethod]
    [DataRow("dotnetcloud.files")]
    [DataRow("dotnetcloud.chat")]
    [DataRow("dotnetcloud.contacts")]
    [DataRow("dotnetcloud.calendar")]
    [DataRow("dotnetcloud.notes")]
    [DataRow("dotnetcloud.tracks")]
    [DataRow("dotnetcloud.photos")]
    [DataRow("dotnetcloud.music")]
    [DataRow("dotnetcloud.video")]
    [DataRow("dotnetcloud.ai")]
    [DataRow("dotnetcloud.bookmarks")]
    [DataRow("dotnetcloud.email")]
    [DataRow("dotnetcloud.about")]
    [DataRow("files")]
    [DataRow("dotnetcloud.not-a-real-module")]
    public void GetPath_IconReturnedByModuleIconProvider_ReturnsPathData(string moduleId)
    {
        var icon = ModuleIconProvider.GetIcon(moduleId, "widgets");

        Assert.IsTrue(
            MaterialSvgIcons.HasPath(icon),
            $"Module '{moduleId}' maps to icon '{icon}', which has no SVG path and would render as text.");
    }

    /// <summary>
    /// Icons referenced by the Photos gallery pager (first / previous / next / last page).
    /// A missing path renders the raw icon name as text inside the button.
    /// </summary>
    [TestMethod]
    [DataRow("first_page")]
    [DataRow("last_page")]
    [DataRow("chevron_left")]
    [DataRow("chevron_right")]
    public void GetPath_IconUsedByPhotosPager_ReturnsPathData(string icon)
    {
        Assert.IsTrue(MaterialSvgIcons.HasPath(icon), $"Icon '{icon}' has no SVG path and would render as text.");
        var path = MaterialSvgIcons.GetPath(icon);
        Assert.IsNotNull(path, $"Icon '{icon}' returned a null path.");
        Assert.IsTrue(path!.Length > 10, $"Icon '{icon}' path data is unexpectedly short.");
    }

    /// <summary>
    /// Icons referenced by the Collabora document editor header (fullscreen toggle, in both its
    /// enter and exit states). A missing path renders the raw icon name as text in the button.
    /// </summary>
    [TestMethod]
    [DataRow("fullscreen")]
    [DataRow("fullscreen_exit")]
    public void GetPath_IconUsedByDocumentEditorFullscreen_ReturnsPathData(string icon)
    {
        Assert.IsTrue(MaterialSvgIcons.HasPath(icon), $"Icon '{icon}' has no SVG path and would render as text.");
        var path = MaterialSvgIcons.GetPath(icon);
        Assert.IsNotNull(path, $"Icon '{icon}' returned a null path.");
        Assert.IsTrue(path!.Length > 10, $"Icon '{icon}' path data is unexpectedly short.");
    }

    /// <summary>
    /// Icons referenced by the AI assistant page: the sidebar new-chat / rename / delete
    /// controls, the welcome robot, the per-message avatar (user and assistant), the copy
    /// buttons and their "copied" confirmation, and the composer send button. A missing path
    /// renders the raw icon name as text — the assistant avatar showed the word "assistant"
    /// and each copy button showed "copy" next to its label.
    /// </summary>
    [TestMethod]
    [DataRow("add")]
    [DataRow("edit")]
    [DataRow("delete")]
    [DataRow("help")]
    [DataRow("smart_toy")]
    [DataRow("person")]
    [DataRow("assistant")]
    [DataRow("copy")]
    [DataRow("check")]
    [DataRow("send")]
    public void GetPath_IconUsedByAiAssistantPage_ReturnsPathData(string icon)
    {
        Assert.IsTrue(MaterialSvgIcons.HasPath(icon), $"Icon '{icon}' has no SVG path and would render as text.");
        var path = MaterialSvgIcons.GetPath(icon);
        Assert.IsNotNull(path, $"Icon '{icon}' returned a null path.");
        Assert.IsTrue(path!.Length > 10, $"Icon '{icon}' path data is unexpectedly short.");
    }

    [TestMethod]
    public void GetPath_UnknownIcon_ReturnsNull()
    {
        var result = MaterialSvgIcons.GetPath("definitely-not-a-real-icon-xyz");

        Assert.IsNull(result);
    }

    [TestMethod]
    public void HasPath_UnknownIcon_ReturnsFalse()
    {
        var result = MaterialSvgIcons.HasPath("definitely-not-a-real-icon-xyz");

        Assert.IsFalse(result);
    }

    /// <summary>
    /// Every icon a Razor file asks for by name must resolve to path data.
    /// </summary>
    /// <remarks>
    /// <see cref="MaterialIcon"/> renders an unknown name as the literal text of that name, so a typo
    /// or a forgotten entry ships as the word "shield" on screen — which is exactly what happened in
    /// the consent bar. This walks the tree instead of trusting a hand-maintained list: it catches new
    /// usages anywhere in <c>src/</c>, including module UIs.
    /// <para>
    /// Both forms are checked: a plain literal (<c>Icon="home"</c>) and the icon names inside a bound
    /// expression (<c>Icon="@(flag ? "check" : "copy")"</c>). The second form is why the AI page
    /// showed the words "assistant" and "copy" — the earlier gate skipped every <c>@…</c> value.
    /// Only the ternary result branches are inspected (everything after the first <c>?</c>), so
    /// comparison operands such as <c>_goal.Type == "objective"</c> are not mistaken for icon names.
    /// </para>
    /// </remarks>
    [TestMethod]
    public void EveryIconNameUsedInRazor_ResolvesToPathData()
    {
        var repoRoot = FindRepositoryRoot();
        var razorFiles = Directory
            .EnumerateFiles(Path.Combine(repoRoot, "src"), "*.razor", SearchOption.AllDirectories)
            .ToArray();

        Assert.IsTrue(razorFiles.Length > 20, $"Expected to scan the Razor tree, found {razorFiles.Length} file(s).");

        var literal = new Regex("\\bIcon\\s*=\\s*\"(?<name>[^\"@{}]+)\"", RegexOptions.CultureInvariant);
        var bound = new Regex("\\bIcon\\s*=\\s*\"@\\((?<expr>.*?)\\)\"", RegexOptions.CultureInvariant | RegexOptions.Singleline);
        var iconName = new Regex("\"(?<name>[a-z][a-z0-9_]*)\"", RegexOptions.CultureInvariant);
        var missing = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);

        foreach (var file in razorFiles)
        {
            var relative = Path.GetRelativePath(repoRoot, file).Replace('\\', '/');
            var content = File.ReadAllText(file);

            foreach (Match match in literal.Matches(content))
            {
                Record(match.Groups["name"].Value.Trim(), relative);
            }

            foreach (Match match in bound.Matches(content))
            {
                var expression = match.Groups["expr"].Value;
                var firstQuestion = expression.IndexOf('?', StringComparison.Ordinal);
                if (firstQuestion < 0)
                {
                    continue;
                }

                foreach (Match name in iconName.Matches(expression[firstQuestion..]))
                {
                    Record(name.Groups["name"].Value, relative);
                }
            }
        }

        Assert.AreEqual(
            0,
            missing.Count,
            "These icon names have no SVG path and would render as text. Add them to MaterialSvgIcons:"
            + string.Concat(missing.Select(pair => $"{Environment.NewLine}  {pair.Key} ({string.Join(", ", pair.Value)})")));

        void Record(string name, string source)
        {
            if (name.Length == 0 || MaterialSvgIcons.HasPath(name))
            {
                return;
            }

            if (!missing.TryGetValue(name, out var files))
            {
                files = new SortedSet<string>(StringComparer.Ordinal);
                missing[name] = files;
            }

            files.Add(source);
        }
    }

    /// <summary>
    /// Every icon the Email module sidebar can emit (literal and computed). A missing path renders the
    /// raw icon name as text, which is exactly how "draft" appeared in the sidebar instead of a glyph.
    /// </summary>
    [TestMethod]
    [DataRow("move_to_inbox")]
    [DataRow("outbox")]
    [DataRow("drafts")]
    [DataRow("draft")]
    [DataRow("delete")]
    [DataRow("block")]
    [DataRow("inventory_2")]
    [DataRow("folder")]
    [DataRow("chevron_left")]
    [DataRow("chevron_right")]
    [DataRow("create_new_folder")]
    [DataRow("edit")]
    [DataRow("person_add")]
    [DataRow("settings")]
    [DataRow("sync")]
    [DataRow("help")]
    [DataRow("mail")]
    [DataRow("arrow_back")]
    [DataRow("download")]
    [DataRow("close")]
    [DataRow("attach_file")]
    [DataRow("image")]
    [DataRow("picture_as_pdf")]
    [DataRow("text_snippet")]
    [DataRow("music_note")]
    [DataRow("movie")]
    [DataRow("article")]
    [DataRow("table_chart")]
    [DataRow("slideshow")]
    public void GetPath_IconUsedByEmailSidebar_ReturnsPathData(string icon)
    {
        Assert.IsTrue(MaterialSvgIcons.HasPath(icon), $"Icon '{icon}' has no SVG path and would render as text.");
        var path = MaterialSvgIcons.GetPath(icon);
        Assert.IsNotNull(path, $"Icon '{icon}' returned a null path.");
        Assert.IsTrue(path!.Length > 10, $"Icon '{icon}' path data is unexpectedly short.");
    }

    /// <summary>
    /// The plural and singular draft icons must both resolve: the sidebar emits <c>drafts</c> while
    /// module builds packed against the older name still emit <c>draft</c>.
    /// </summary>
    [TestMethod]
    public void GetPath_DraftAliases_ShareTheSamePathData()
    {
        Assert.AreEqual(MaterialSvgIcons.GetPath("drafts"), MaterialSvgIcons.GetPath("draft"));
    }

    /// <summary>
    /// Icons referenced by the plain-text editor toolbar (undo/redo, indent/outdent, find
    /// navigation, word wrap). A missing path renders the raw icon name as text in the button.
    /// </summary>
    [TestMethod]
    [DataRow("undo")]
    [DataRow("redo")]
    [DataRow("format_indent_increase")]
    [DataRow("format_indent_decrease")]
    [DataRow("wrap_text")]
    [DataRow("keyboard_arrow_up")]
    [DataRow("keyboard_arrow_down")]
    [DataRow("search")]
    [DataRow("close")]
    public void GetPath_IconUsedByTextEditorToolbar_ReturnsPathData(string icon)
    {
        Assert.IsTrue(MaterialSvgIcons.HasPath(icon), $"Icon '{icon}' has no SVG path and would render as text.");
        var path = MaterialSvgIcons.GetPath(icon);
        Assert.IsNotNull(path, $"Icon '{icon}' returned a null path.");
        Assert.IsTrue(path!.Length > 10, $"Icon '{icon}' path data is unexpectedly short.");
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "DotNetCloud.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        Assert.Fail($"Could not locate DotNetCloud.sln above {AppContext.BaseDirectory}.");
        return string.Empty;
    }
}
