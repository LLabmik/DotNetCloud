using System.Security.Claims;
using System.Text.Json;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Errors;
using DotNetCloud.Modules.Notes.Host.Controllers;
using DotNetCloud.Modules.Notes.Services;
using DotNetCloud.UI.Shared.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Modules.Notes.Tests;

/// <summary>
/// Tests for the version-history delete endpoints: the Notes services throw
/// <see cref="ValidationException"/> with the error code as the field name, and the
/// controller must map that to a 404 carrying the NOTE_* code.
/// </summary>
[TestClass]
public class NotesControllerVersionDeleteTests
{
    private static readonly Guid UserId = Guid.CreateVersion7();

    [TestMethod]
    public async Task DeleteVersionAsync_UnknownNote_ReturnsNotFoundWithNoteCode()
    {
        var noteId = Guid.CreateVersion7();
        var versionId = Guid.CreateVersion7();
        var service = new Mock<INoteService>();
        service.Setup(s => s.DeleteVersionAsync(noteId, versionId, It.IsAny<CallerContext>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ValidationException(ErrorCodes.NoteNotFound, "Note not found or access denied."));
        var controller = CreateController(service.Object);

        var result = await controller.DeleteVersionAsync(noteId, versionId);

        AssertNotFound(result, ErrorCodes.NoteNotFound, "Note not found or access denied.");
    }

    [TestMethod]
    public async Task DeleteVersionAsync_UnknownVersion_ReturnsNotFoundWithVersionCode()
    {
        var noteId = Guid.CreateVersion7();
        var versionId = Guid.CreateVersion7();
        var service = new Mock<INoteService>();
        service.Setup(s => s.DeleteVersionAsync(noteId, versionId, It.IsAny<CallerContext>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ValidationException(ErrorCodes.NoteVersionNotFound, "Note version not found."));
        var controller = CreateController(service.Object);

        var result = await controller.DeleteVersionAsync(noteId, versionId);

        AssertNotFound(result, ErrorCodes.NoteVersionNotFound, "Note version not found.");
    }

    [TestMethod]
    public async Task DeleteAllVersionsAsync_UnknownNote_ReturnsNotFoundWithNoteCode()
    {
        var noteId = Guid.CreateVersion7();
        var service = new Mock<INoteService>();
        service.Setup(s => s.DeleteAllVersionsAsync(noteId, It.IsAny<CallerContext>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ValidationException(ErrorCodes.NoteNotFound, "Note not found or access denied."));
        var controller = CreateController(service.Object);

        var result = await controller.DeleteAllVersionsAsync(noteId);

        AssertNotFound(result, ErrorCodes.NoteNotFound, "Note not found or access denied.");
    }

    [TestMethod]
    public async Task DeleteAllVersionsAsync_OwnedNote_ReturnsDeletedCount()
    {
        var noteId = Guid.CreateVersion7();
        var service = new Mock<INoteService>();
        service.Setup(s => s.DeleteAllVersionsAsync(noteId, It.IsAny<CallerContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(3);
        var controller = CreateController(service.Object);

        var result = await controller.DeleteAllVersionsAsync(noteId);

        var ok = Assert.IsInstanceOfType<OkObjectResult>(result);
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(ok.Value));
        Assert.AreEqual(3, document.RootElement.GetProperty("data").GetProperty("deleted").GetInt32());
    }

    private static void AssertNotFound(IActionResult result, string expectedCode, string expectedMessage)
    {
        var notFound = Assert.IsInstanceOfType<NotFoundObjectResult>(result);
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(notFound.Value));
        var error = document.RootElement.GetProperty("error");
        Assert.AreEqual(expectedCode, error.GetProperty("code").GetString());
        Assert.AreEqual(expectedMessage, error.GetProperty("message").GetString());
    }

    private static NotesController CreateController(INoteService noteService)
    {
        var controller = new NotesController(
            noteService,
            Mock.Of<INoteFolderService>(),
            Mock.Of<INoteShareService>(),
            Mock.Of<IMarkdownRenderer>(),
            NullLogger<NotesController>.Instance);

        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, UserId.ToString())], "TestAuth");
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) },
        };

        return controller;
    }
}
