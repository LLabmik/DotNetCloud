using System.Security.Claims;
using System.Text.Json;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Modules.Calendar.Host.Controllers;
using DotNetCloud.Modules.Calendar.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Modules.Calendar.Tests;

/// <summary>
/// Locks the REST contract between <see cref="CalendarController.SearchContactsAsync"/>
/// and <see cref="ContactSearchResultDto"/> — in particular that email addresses survive
/// serialization (they were previously value tuples, which System.Text.Json emitted as <c>{}</c>).
/// </summary>
[TestClass]
public class CalendarControllerContactSearchTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    [TestMethod]
    public async Task SearchContactsAsync_WithMatchingContact_SerializesEmailsForClientDeserialization()
    {
        var userId = Guid.CreateVersion7();
        var contactId = Guid.CreateVersion7();
        var contactDirectory = new Mock<IContactDirectory>();
        contactDirectory
            .Setup(d => d.SearchContactsWithEmailsAsync(userId, "Ali", It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new ContactSearchResult
                {
                    ContactId = contactId,
                    DisplayName = "Alice Smith",
                    Emails = [("alice@work.com", "work")]
                }
            ]);

        var controller = CreateController(userId, contactDirectory.Object);

        var result = await controller.SearchContactsAsync("Ali");

        var ok = Assert.IsInstanceOfType<OkObjectResult>(result);
        var json = JsonSerializer.Serialize(ok.Value, WebJson);
        using var document = JsonDocument.Parse(json);
        var payload = document.RootElement;
        Assert.IsTrue(payload.GetProperty("success").GetBoolean());

        // Deserialize through the exact DTO + options the module REST client uses.
        var contacts = JsonSerializer.Deserialize<IReadOnlyList<ContactSearchResultDto>>(
            payload.GetProperty("data").GetRawText(), WebJson);

        Assert.IsNotNull(contacts);
        Assert.AreEqual(1, contacts.Count);
        Assert.AreEqual(contactId, contacts[0].ContactId);
        Assert.AreEqual("Alice Smith", contacts[0].DisplayName);
        Assert.AreEqual(1, contacts[0].Emails.Count);
        Assert.AreEqual("alice@work.com", contacts[0].Emails[0].Address);
        Assert.AreEqual("work", contacts[0].Emails[0].Label);
    }

    [TestMethod]
    [DataRow(5000, 50)]
    [DataRow(0, 1)]
    [DataRow(-3, 1)]
    public async Task SearchContactsAsync_WithOutOfRangeMaxResults_ClampsToSafeRange(int requested, int expected)
    {
        var userId = Guid.CreateVersion7();
        var contactDirectory = new Mock<IContactDirectory>();
        contactDirectory
            .Setup(d => d.SearchContactsWithEmailsAsync(userId, "Ali", It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var controller = CreateController(userId, contactDirectory.Object);

        await controller.SearchContactsAsync("Ali", requested);

        contactDirectory.Verify(
            d => d.SearchContactsWithEmailsAsync(userId, "Ali", expected, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task SearchContactsAsync_WithEmptyQuery_ReturnsEmptyEnvelopeWithoutSearching()
    {
        var userId = Guid.CreateVersion7();
        var contactDirectory = new Mock<IContactDirectory>();
        var controller = CreateController(userId, contactDirectory.Object);

        var result = await controller.SearchContactsAsync("   ");

        Assert.IsInstanceOfType<OkObjectResult>(result);
        contactDirectory.Verify(
            d => d.SearchContactsWithEmailsAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    private static CalendarController CreateController(Guid userId, IContactDirectory contactDirectory)
    {
        var controller = new CalendarController(
            Mock.Of<ICalendarService>(),
            Mock.Of<ICalendarEventService>(),
            Mock.Of<ICalendarShareService>(),
            Mock.Of<IICalendarService>(),
            contactDirectory,
            NullLogger<CalendarController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.NameIdentifier, userId.ToString())
                    ], "TestAuth"))
                }
            }
        };

        return controller;
    }
}
