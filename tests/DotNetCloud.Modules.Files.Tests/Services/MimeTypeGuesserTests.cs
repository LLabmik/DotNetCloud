using DotNetCloud.Modules.Files.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCloud.Modules.Files.Tests.Services;

[TestClass]
public class MimeTypeGuesserTests
{
    /// <summary>
    /// Every extension Collabora Online advertises for Writer, Calc, Impress and Draw in WOPI
    /// discovery (edit/view) that the Files browser "New Document" list can offer — i.e. discovery
    /// minus the native-editor extensions. Snapshot from Collabora CODE 26.04 discovery.
    /// </summary>
    private static readonly string[] NewDocumentExtensions =
    [
        "123", "602", "abw", "bmp", "cdr", "cgm", "cwk", "dbf", "dif", "doc", "docm", "docx",
        "dot", "dotm", "dotx", "dxf", "emf", "fb2", "fh", "fodg", "fodp", "fods", "fodt", "gif",
        "gnumeric", "hwp", "jpeg", "jpg", "key", "lrf", "mw", "numbers", "odg", "odm", "odp", "ods",
        "odt", "otg", "oth", "otm", "otp", "ots", "ott", "p65", "pages", "pdb", "png", "pot",
        "potm", "potx", "ppsx", "ppt", "pptm", "pptx", "pub", "qpw", "rtf", "slk", "stc", "std",
        "sti", "stw", "svg", "sxc", "sxd", "sxg", "sxi", "sxw", "tiff", "tsv", "vsd", "vsdx",
        "vss", "wb1", "wk1", "wks", "wmf", "wpd", "wpg", "wps", "wq1", "wq2", "wri", "xla",
        "xlr", "xls", "xlsb", "xlsm", "xlsx", "xltm", "xltx",
    ];

    [TestMethod]
    public void FromExtension_EveryNewDocumentExtension_HasRealMimeType()
    {
        var unmapped = NewDocumentExtensions
            .Where(ext => MimeTypeGuesser.FromExtension(ext) is null)
            .ToList();

        Assert.AreEqual(0, unmapped.Count,
            $"New Document extensions without a MIME mapping: {string.Join(", ", unmapped)}");
    }

    [TestMethod]
    public void FromExtension_OfficeExtensions_DoNotFallBackToPlainText()
    {
        foreach (var ext in NewDocumentExtensions)
        {
            var mime = MimeTypeGuesser.FromExtension(ext);
            Assert.IsNotNull(mime, $"{ext} has no MIME type.");
            Assert.AreNotEqual("text/plain", mime, $"{ext} must not be mapped to text/plain.");
        }
    }

    [TestMethod]
    public void FromExtension_KnownOfficeFormats_ReturnsExpectedMimeTypes()
    {
        Assert.AreEqual("application/msword", MimeTypeGuesser.FromExtension("doc"));
        Assert.AreEqual("application/vnd.oasis.opendocument.text-flat-xml", MimeTypeGuesser.FromExtension(".fodt"));
        Assert.AreEqual("application/vnd.oasis.opendocument.text-master", MimeTypeGuesser.FromExtension("odm"));
        Assert.AreEqual("application/vnd.ms-excel.sheet.binary.macroEnabled.12", MimeTypeGuesser.FromExtension("xlsb"));
        Assert.AreEqual("application/vnd.oasis.opendocument.spreadsheet-template", MimeTypeGuesser.FromExtension("ots"));
        Assert.AreEqual("application/vnd.ms-powerpoint.presentation.macroEnabled.12", MimeTypeGuesser.FromExtension("pptm"));
        Assert.AreEqual("application/vnd.oasis.opendocument.presentation-flat-xml", MimeTypeGuesser.FromExtension("fodp"));
        Assert.AreEqual("application/vnd.oasis.opendocument.graphics", MimeTypeGuesser.FromExtension("odg"));
        Assert.AreEqual("application/vnd.oasis.opendocument.graphics-template", MimeTypeGuesser.FromExtension("otg"));
        Assert.AreEqual("application/vnd.sun.xml.writer.global", MimeTypeGuesser.FromExtension("sxg"));
        Assert.AreEqual("application/vnd.visio", MimeTypeGuesser.FromExtension("vsd"));
    }

    [TestMethod]
    public void FromExtension_UnknownExtension_ReturnsNull()
    {
        Assert.IsNull(MimeTypeGuesser.FromExtension("zzz"));
        Assert.IsNull(MimeTypeGuesser.FromExtension(null));
        Assert.IsNull(MimeTypeGuesser.FromExtension("   "));
        Assert.IsNull(MimeTypeGuesser.FromExtension("."));
    }

    [TestMethod]
    public void FromFileName_UsesSameMapping()
    {
        Assert.AreEqual("application/vnd.oasis.opendocument.spreadsheet", MimeTypeGuesser.FromFileName("Budget.ODS"));
        Assert.AreEqual("text/markdown", MimeTypeGuesser.FromFileName("C:\\docs\\README.md"));
    }
}
