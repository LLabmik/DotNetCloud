using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using DotNetCloud.Modules.Sdk.Api;
using Google.Protobuf;
using Grpc.Net.Client;
using ModuleApiV1 = DotNetCloud.Core.Grpc.ModuleApi.V1;

namespace DotNetCloud.Modules.Sdk.Tests;

/// <summary>
/// Tests for the gRPC SDK client against a fake gRPC transport: it must call the canonical module
/// API method and map the wire shape onto the SDK model.
/// </summary>
[TestClass]
public class DncModuleApiClientTests
{
    private const string ModuleId = "org.example.test";

    [TestMethod]
    public async Task GetNodeInfoAsync_Found_ReturnsTheNode()
    {
        var nodeId = Guid.CreateVersion7().ToString();
        var handler = new GrpcHandler(_ => Grpc(
            new ModuleApiV1.GetFileInfoResponse
            {
                Found = true,
                Node = new ModuleApiV1.ModuleFileNode
                {
                    Id = nodeId,
                    Name = "Boards",
                    NodeType = "Folder",
                    MimeType = string.Empty,
                    ParentId = string.Empty,
                    UpdatedAt = string.Empty,
                },
            }));

        using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = handler,
            DisposeHttpClient = false,
        });
        using var client = new DncModuleApiClient(new ModuleEnvironment(ModuleId, "http://localhost"), channel);

        var node = await client.GetNodeInfoAsync(nodeId);

        Assert.IsNotNull(node);
        Assert.AreEqual(nodeId, node!.Id);
        Assert.AreEqual("Boards", node.Name);
        Assert.AreEqual("Folder", node.NodeType);
        Assert.AreEqual("/dotnetcloud.moduleapi.v1.ModuleApi/GetFileInfo", handler.LastRequest!.RequestUri!.AbsolutePath);
    }

    [TestMethod]
    public async Task GetNodeInfoAsync_NotFound_ReturnsNull()
    {
        var nodeId = Guid.CreateVersion7().ToString();
        var handler = new GrpcHandler(_ => Grpc(new ModuleApiV1.GetFileInfoResponse { Found = false }));

        using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = handler,
            DisposeHttpClient = false,
        });
        using var client = new DncModuleApiClient(new ModuleEnvironment(ModuleId, "http://localhost"), channel);

        Assert.IsNull(await client.GetNodeInfoAsync(nodeId));
    }

    [TestMethod]
    public async Task DeleteModuleFileSharesAsync_ReturnsRemovedCount()
    {
        var handler = new GrpcHandler(_ => Grpc(
            new ModuleApiV1.DeleteModuleFileSharesResponse { Success = true, Removed = 2 }));

        using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = handler,
            DisposeHttpClient = false,
        });
        using var client = new DncModuleApiClient(new ModuleEnvironment(ModuleId, "http://localhost"), channel);

        var removed = await client.DeleteModuleFileSharesAsync(
            Guid.CreateVersion7().ToString(),
            "User",
            Guid.CreateVersion7().ToString());

        Assert.AreEqual(2, removed);
        Assert.AreEqual("/dotnetcloud.moduleapi.v1.ModuleApi/DeleteModuleFileShares", handler.LastRequest!.RequestUri!.AbsolutePath);
    }

    [TestMethod]
    public async Task ExecuteAdminOperationAsync_MapsTheOutcomeAndCallsTheAdminRpc()
    {
        var handler = new GrpcHandler(_ => Grpc(
            new ModuleApiV1.ExecuteAdminOperationResponse
            {
                Success = true,
                Output = "2.0.4",
                ErrorCode = string.Empty,
                ErrorMessage = string.Empty,
                DurationMs = 12,
            }));

        using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = handler,
            DisposeHttpClient = false,
        });
        using var client = new DncModuleApiClient(new ModuleEnvironment(ModuleId, "http://localhost"), channel);

        var result = await client.ExecuteAdminOperationAsync("module.restart", "dotnetcloud.notes");

        Assert.IsTrue(result.Success);
        Assert.AreEqual("2.0.4", result.Output);
        Assert.AreEqual(string.Empty, result.ErrorCode);
        Assert.AreEqual(12, result.DurationMs);
        Assert.AreEqual("/dotnetcloud.moduleapi.v1.ModuleApi/ExecuteAdminOperation", handler.LastRequest!.RequestUri!.AbsolutePath);
    }

    [TestMethod]
    public async Task ExecuteAdminOperationAsync_Refusal_MapsTheStableErrorCode()
    {
        var handler = new GrpcHandler(_ => Grpc(
            new ModuleApiV1.ExecuteAdminOperationResponse
            {
                Success = false,
                Output = string.Empty,
                ErrorCode = "REFUSED",
                ErrorMessage = "required module",
                DurationMs = 3,
            }));

        using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = handler,
            DisposeHttpClient = false,
        });
        using var client = new DncModuleApiClient(new ModuleEnvironment(ModuleId, "http://localhost"), channel);

        var result = await client.ExecuteAdminOperationAsync("module.stop", "dotnetcloud.files");

        Assert.IsFalse(result.Success);
        Assert.AreEqual("REFUSED", result.ErrorCode);
        Assert.AreEqual("required module", result.ErrorMessage);
    }

    private static HttpResponseMessage Grpc(IMessage message)
    {
        var payload = message.ToByteArray();
        var body = new byte[5 + payload.Length];
        BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(1, 4), payload.Length);
        payload.CopyTo(body, 5);

        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Version = HttpVersion.Version20,
            Content = new ByteArrayContent(body),
        };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");
        response.TrailingHeaders.Add("grpc-status", "0");
        return response;
    }

    private sealed class GrpcHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public GrpcHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) => _responder = responder;

        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(_responder(request));
        }
    }
}
