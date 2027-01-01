using DotNetCloud.Client.Core.Transfer;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCloud.Client.Core.Tests.Transfer;

[TestClass]
public class FileContentTypesTests
{
    /// <summary>
    /// Every extension Collabora Online advertises for Writer, Calc, Impress and Draw in WOPI
    /// discovery (edit/view) that the "New Document" list can offer. Kept in sync with the
    /// server-side <c>MimeTypeGuesserTests</c> so the client and server mappings cannot drift.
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
            .Where(ext => FileContentTypes.FromExtension(ext) is null)
            .ToList();

        Assert.AreEqual(0, unmapped.Count,
            $"New Document extensions without a client MIME mapping: {string.Join(", ", unmapped)}");
    }

    [TestMethod]
    public void FromExtension_AcceptsDottedAndUpperCasedExtension()
    {
        Assert.AreEqual(
            "application/vnd.oasis.opendocument.spreadsheet",
            FileContentTypes.FromExtension(".ODS"));
    }

    [TestMethod]
    public void FromExtension_UnknownExtension_ReturnsNull()
    {
        Assert.IsNull(FileContentTypes.FromExtension("zzz"));
        Assert.IsNull(FileContentTypes.FromExtension(null));
    }
}
