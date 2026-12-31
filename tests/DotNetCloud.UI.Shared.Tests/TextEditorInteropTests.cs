using DotNetCloud.UI.Shared.Components.Editors;

namespace DotNetCloud.UI.Shared.Tests;

/// <summary>
/// Tests for <see cref="TextEditorInterop"/>. The interop names are the only contract between
/// <see cref="TextEditor"/> and <c>wwwroot/js/text-editor.js</c>, so a rename on either side would
/// break the editing helpers silently; these tests pin the shape of that contract.
/// </summary>
[TestClass]
public sealed class TextEditorInteropTests
{
    [TestMethod]
    public void JsObject_IsAValidJavaScriptIdentifierSegment()
    {
        var name = TextEditorInterop.JsObject;

        Assert.IsFalse(string.IsNullOrWhiteSpace(name), "The editor needs a JS helper object name.");
        Assert.AreEqual(name, name.Trim());
        Assert.IsTrue(
            name.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '$'),
            $"JS global '{name}' is not a valid identifier segment.");
    }

    [TestMethod]
    public void MethodIdentifiers_PointAtTheGlobalHelper()
    {
        Assert.AreEqual("dotnetcloudTextEditor.readState", ReadStateIdentifier());
        Assert.AreEqual("dotnetcloudTextEditor.writeState", WriteStateIdentifier());
        Assert.AreEqual("dotnetcloudTextEditor.selectRange", SelectRangeIdentifier());
        Assert.AreEqual("dotnetcloudTextEditor.attach", AttachIdentifier());
        Assert.AreEqual("dotnetcloudTextEditor.detach", DetachIdentifier());
        Assert.AreEqual("dotnetcloudTextEditor.fetchText", FetchTextIdentifier());
        Assert.AreEqual("dotnetcloudTextEditor.saveText", SaveTextIdentifier());
    }

    // Read through a call so the assertions are not compile-time constants the analyzers can fold.
    private static string ReadStateIdentifier() => TextEditorInterop.ReadState;
    private static string WriteStateIdentifier() => TextEditorInterop.WriteState;
    private static string SelectRangeIdentifier() => TextEditorInterop.SelectRange;
    private static string AttachIdentifier() => TextEditorInterop.Attach;
    private static string DetachIdentifier() => TextEditorInterop.Detach;
    private static string FetchTextIdentifier() => TextEditorInterop.FetchText;
    private static string SaveTextIdentifier() => TextEditorInterop.SaveText;

    [TestMethod]
    public void MethodNames_AreDistinctAndNonEmpty()
    {
        var names = new[]
        {
            TextEditorInterop.ReadStateMethod,
            TextEditorInterop.WriteStateMethod,
            TextEditorInterop.SelectRangeMethod,
            TextEditorInterop.AttachMethod,
            TextEditorInterop.DetachMethod,
            TextEditorInterop.FetchTextMethod,
            TextEditorInterop.SaveTextMethod
        };

        Assert.IsTrue(names.All(n => !string.IsNullOrWhiteSpace(n)));
        Assert.AreEqual(names.Length, names.Distinct(StringComparer.Ordinal).Count());
    }

    [TestMethod]
    public void TextEditorState_Selection_CombinesStartAndEnd()
    {
        var state = new TextEditorState { Value = "hello", SelectionStart = 1, SelectionEnd = 4 };

        Assert.AreEqual(new TextEditorRange(1, 4), state.Selection);
    }

    [TestMethod]
    public void TextEditorState_Default_IsAnEmptyDocument()
    {
        var state = new TextEditorState();

        Assert.AreEqual(string.Empty, state.Value);
        Assert.IsTrue(state.Selection.IsCollapsed);
    }
}
