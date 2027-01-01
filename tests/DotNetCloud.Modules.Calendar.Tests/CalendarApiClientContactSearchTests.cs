using System.Net;
using System.Text;
using System.Text.Json;
using DotNetCloud.Modules.Calendar.Services;

namespace DotNetCloud.Modules.Calendar.Tests;

[TestClass]
public class CalendarApiClientContactSearchTests
{
    private sealed class StubHttpMessageHandler(string json) : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }

    [TestMethod]
    public async Task SearchContactsAsync_EnvelopeWithEmails_ReturnsContactsWithEmailData()
    {
        const string json = """
        {
          "success": true,
          "data": [
            {
              "contactId": "11111111-1111-1111-1111-111111111111",
              "displayName": "Alice Smith",
              "emails": [
                { "address": "alice@work.com", "label": "work" }
              ]
            }
          ]
        }
        """;
        var handler = new StubHttpMessageHandler(json);
        using var http = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://localhost/")
        };
        var client = new CalendarApiClient(http);

        var results = await client.SearchContactsAsync("Ali");

        Assert.IsNotNull(handler.RequestUri);
        Assert.AreEqual(
            "/api/v1/calendars/contacts/search?query=Ali&maxResults=10",
            handler.RequestUri.PathAndQuery);
        Assert.AreEqual(1, results.Count);
        Assert.AreEqual(Guid.Parse("11111111-1111-1111-1111-111111111111"), results[0].ContactId);
        Assert.AreEqual("Alice Smith", results[0].DisplayName);
        Assert.AreEqual(1, results[0].Emails.Count);
        Assert.AreEqual("alice@work.com", results[0].Emails[0].Address);
        Assert.AreEqual("work", results[0].Emails[0].Label);
    }

    [TestMethod]
    public void ContactSearchResultDto_JsonRoundTrip_PreservesEmails()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var original = new ContactSearchResultDto
        {
            ContactId = Guid.NewGuid(),
            DisplayName = "Alice Smith",
            Emails = [new ContactSearchEmailDto { Address = "alice@work.com", Label = "work" }]
        };

        var json = JsonSerializer.Serialize(original, options);
        var roundTrip = JsonSerializer.Deserialize<ContactSearchResultDto>(json, options);

        Assert.IsNotNull(roundTrip);
        Assert.AreEqual(original.ContactId, roundTrip.ContactId);
        Assert.AreEqual("Alice Smith", roundTrip.DisplayName);
        Assert.AreEqual(1, roundTrip.Emails.Count);
        Assert.AreEqual("alice@work.com", roundTrip.Emails[0].Address);
        Assert.AreEqual("work", roundTrip.Emails[0].Label);
    }
}
