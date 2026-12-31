using System.Net;
using System.Net.Http;
using System.Text;
using DotNetCloud.Client.Android.Files;
using DotNetCloud.Client.Android.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace DotNetCloud.Client.Android.Tests.Files;

/// <summary>
/// Wire-level tests for the plain-text editor's content fetch
/// (<c>GET /api/v1/files/{id}/content</c>): size limit, BOM handling and request shape.
/// </summary>
[TestClass]
public sealed class HttpFileRestClientTextContentTests
{
    private const string ServerUrl = "https://example.com:15443";
    private const string AccessToken = "test-access-token-123";

    [TestMethod]
    public async Task GetTextContentAsync_TextBody_ReturnsTheTextAndUsesTheContentEndpoint()
    {
        var nodeId = Guid.NewGuid();
        var (client, handler) = CreateClient(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("hello world", Encoding.UTF8, "text/plain")
        });

        var text = await client.GetTextContentAsync(ServerUrl, AccessToken, nodeId);

        Assert.AreEqual("hello world", text);
        Assert.AreEqual(HttpMethod.Get, handler.LastRequest!.Method);
        Assert.AreEqual($"{ServerUrl}/api/v1/files/{nodeId}/content", handler.LastRequest.RequestUri!.ToString());
        Assert.AreEqual("Bearer", handler.LastRequest.Headers.Authorization?.Scheme);
    }

    [TestMethod]
    public async Task GetTextContentAsync_Utf8Bom_IsStripped()
    {
        var bom = new byte[] { 0xEF, 0xBB, 0xBF };
        var body = bom.Concat(Encoding.UTF8.GetBytes("hello")).ToArray();
        var (client, _) = CreateClient(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(body)
        });

        var text = await client.GetTextContentAsync(ServerUrl, AccessToken, Guid.NewGuid());

        Assert.AreEqual("hello", text);
    }

    [TestMethod]
    public async Task GetTextContentAsync_OversizedBody_ThrowsTooLargeWithoutReadingIt()
    {
        var oversized = new byte[TextEditorLimits.MaxEditableBytes + 1];
        var (client, _) = CreateClient(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(oversized)
        });

        var ex = await Assert.ThrowsExactlyAsync<TextFileTooLargeException>(
            () => client.GetTextContentAsync(ServerUrl, AccessToken, Guid.NewGuid()));

        Assert.AreEqual(TextEditorLimits.MaxEditableBytes + 1, ex.SizeBytes);
        Assert.AreEqual(TextEditorLimits.MaxEditableBytes, ex.MaxBytes);
    }

    [TestMethod]
    public async Task GetTextContentAsync_ServerError_Throws()
    {
        var (client, _) = CreateClient(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        await Assert.ThrowsAsync<HttpRequestException>(
            () => client.GetTextContentAsync(ServerUrl, AccessToken, Guid.NewGuid()));
    }

    // ── Helpers ──────────────────────────────────────────────────────

    private static (HttpFileRestClient Client, RecordingHandler Handler) CreateClient(
        Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var handler = new RecordingHandler(respond);
        var http = new HttpClient(handler);
        var client = new HttpFileRestClient(http, NullLogger<HttpFileRestClient>.Instance);
        return (client, handler);
    }

    /// <summary>Stub transport that records the last request and returns a scripted response.</summary>
    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

        public RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(_respond(request));
        }
    }
}
