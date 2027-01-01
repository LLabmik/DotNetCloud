using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Modules.AI.Host.Protos;
using DotNetCloud.Modules.AI.Host.Services;
using DotNetCloud.Modules.AI.Models;
using DotNetCloud.Modules.AI.Services;
using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Modules.AI.Tests;

/// <summary>
/// The AI gRPC surface takes the acting user from the verified end-user assertion only: a call
/// without an assertion is rejected and the payload cannot name a user.
/// </summary>
[TestClass]
public class AiGrpcAssertionTests
{
    private static (AiGrpcService Service, Mock<IAiChatService> Chat) CreateService(Guid? assertedUserId)
    {
        var chat = new Mock<IAiChatService>();
        var settings = new Mock<IAiSettingsProvider>();
        var ollama = new Mock<IOllamaClient>();
        var accessor = new Mock<IModuleUserAssertionAccessor>();
        accessor.Setup(a => a.GetCurrentUserId()).Returns(assertedUserId);

        var service = new AiGrpcService(
            chat.Object,
            settings.Object,
            ollama.Object,
            accessor.Object,
            NullLogger<AiGrpcService>.Instance);

        return (service, chat);
    }

    [TestMethod]
    public async Task ListConversations_WithoutAssertion_ThrowsUnauthenticated()
    {
        var (service, chat) = CreateService(assertedUserId: null);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => service.ListConversations(new ListConversationsRequest(), TestContext()));

        Assert.AreEqual(StatusCode.Unauthenticated, ex.StatusCode);
        chat.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task GetSettings_WithoutAssertion_ThrowsUnauthenticated()
    {
        var (service, _) = CreateService(assertedUserId: null);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => service.GetSettings(new GetSettingsRequest(), TestContext()));

        Assert.AreEqual(StatusCode.Unauthenticated, ex.StatusCode);
    }

    [TestMethod]
    public async Task GetOllamaHealth_WithoutAssertion_ThrowsUnauthenticated()
    {
        var (service, _) = CreateService(assertedUserId: null);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => service.GetOllamaHealth(new GetOllamaHealthRequest(), TestContext()));

        Assert.AreEqual(StatusCode.Unauthenticated, ex.StatusCode);
    }

    [TestMethod]
    public async Task ListConversations_WithAssertion_UsesTheAssertedUser()
    {
        var userId = Guid.CreateVersion7();
        var (service, chat) = CreateService(userId);
        CallerContext? seen = null;
        chat.Setup(c => c.ListConversationsAsync(It.IsAny<CallerContext>(), It.IsAny<CancellationToken>()))
            .Callback<CallerContext, CancellationToken>((caller, _) => seen = caller)
            .ReturnsAsync((IReadOnlyList<Conversation>)Array.Empty<Conversation>());

        var response = await service.ListConversations(new ListConversationsRequest(), TestContext());

        Assert.IsTrue(response.Success);
        Assert.IsNotNull(seen);
        Assert.AreEqual(userId, seen!.UserId);
    }

    [TestMethod]
    public async Task GetConversationStats_WithAssertion_UsesTheAssertedUser()
    {
        var userId = Guid.CreateVersion7();
        var (service, chat) = CreateService(userId);
        Guid? seen = null;
        chat.Setup(c => c.GetConversationStatsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, CancellationToken>((id, _) => seen = id)
            .ReturnsAsync(new AiConversationStatsDto { TotalConversations = 1 });

        var response = await service.GetConversationStats(new GetConversationStatsRequest(), TestContext());

        Assert.IsTrue(response.Success);
        Assert.AreEqual(userId, seen);
    }

    [TestMethod]
    public async Task SendMessage_WithAssertion_PassesTheAssertedCaller()
    {
        var userId = Guid.CreateVersion7();
        var conversationId = Guid.CreateVersion7();
        var (service, chat) = CreateService(userId);
        CallerContext? seen = null;
        chat.Setup(c => c.SendMessageAsync(It.IsAny<CallerContext>(), conversationId, "hi", It.IsAny<CancellationToken>()))
            .Callback<CallerContext, Guid, string, CancellationToken>((caller, _, _, _) => seen = caller)
            .ReturnsAsync(new DotNetCloud.Core.AI.LlmResponse
            {
                Model = "m",
                Message = new DotNetCloud.Core.AI.LlmMessage("assistant", "hello"),
                Done = true,
            });

        var response = await service.SendMessage(
            new SendMessageRequest { ConversationId = conversationId.ToString(), Message = "hi" },
            TestContext());

        Assert.IsTrue(response.Success);
        Assert.AreEqual("hello", response.Content);
        Assert.AreEqual(userId, seen!.UserId);
    }

    private static ServerCallContext TestContext() => new FakeServerCallContext();

    private sealed class FakeServerCallContext : ServerCallContext
    {
        private readonly Metadata _requestHeaders = new();
        private readonly Metadata _responseTrailers = new();
        private readonly Dictionary<object, object> _userState = new();
        private Status _status;

        protected override string MethodCore => "/dotnetcloud.ai.AiService/Test";
        protected override string HostCore => "localhost";
        protected override string PeerCore => "ipv4:127.0.0.1:5000";
        protected override DateTime DeadlineCore => DateTime.UtcNow.AddMinutes(1);
        protected override Metadata RequestHeadersCore => _requestHeaders;
        protected override CancellationToken CancellationTokenCore => CancellationToken.None;
        protected override Metadata ResponseTrailersCore => _responseTrailers;

        protected override Status StatusCore
        {
            get => _status;
            set => _status = value;
        }

        protected override WriteOptions? WriteOptionsCore { get; set; }

        protected override AuthContext AuthContextCore =>
            new("insecure", new Dictionary<string, List<AuthProperty>>());

        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders) => Task.CompletedTask;

        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options) =>
            throw new NotSupportedException();

        protected override IDictionary<object, object> UserStateCore => _userState;
    }
}
