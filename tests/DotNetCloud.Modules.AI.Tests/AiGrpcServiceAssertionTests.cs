using DotNetCloud.Core.AI;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Modules.AI.Host.Protos;
using DotNetCloud.Modules.AI.Host.Services;
using DotNetCloud.Modules.AI.Services;
using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Modules.AI.Tests;

/// <summary>
/// Tests for Phase 7: AI gRPC methods take the acting user from the verified assertion accessor,
/// never from a request payload.
/// </summary>
[TestClass]
public class AiGrpcServiceAssertionTests
{
    private Mock<IAiChatService> _chatService;
    private Mock<IAiSettingsProvider> _settingsProvider;
    private Mock<IOllamaClient> _ollamaClient;
    private ServerCallContext _context;

    [TestInitialize]
    public void Setup()
    {
        _chatService = new Mock<IAiChatService>();
        _settingsProvider = new Mock<IAiSettingsProvider>();
        _ollamaClient = new Mock<IOllamaClient>();
        _context = new FakeServerCallContext();
    }

    [TestMethod]
    public async Task SendMessage_WithoutAssertion_ReturnsFailureAndDoesNotCallChat()
    {
        var service = CreateService(userId: null);

        var response = await service.SendMessage(
            new SendMessageRequest
            {
                ConversationId = Guid.CreateVersion7().ToString(),
                Message = "hello"
            },
            _context);

        Assert.IsFalse(response.Success);
        StringAssert.Contains(response.ErrorMessage, "Authentication is required");
        _chatService.Verify(
            s => s.SendMessageAsync(
                It.IsAny<CallerContext>(),
                It.IsAny<Guid>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task SendMessage_WithAssertion_UsesAssertedUser()
    {
        var userId = Guid.CreateVersion7();
        var conversationId = Guid.CreateVersion7();
        CallerContext? observed = null;
        _chatService
            .Setup(s => s.SendMessageAsync(
                It.IsAny<CallerContext>(),
                conversationId,
                "hello",
                It.IsAny<CancellationToken>()))
            .Callback<CallerContext, Guid, string, CancellationToken>((caller, _, _, _) => observed = caller)
            .ReturnsAsync(new LlmResponse
            {
                Model = "gpt-4o",
                Message = new LlmMessage("assistant", "hi"),
                Done = true
            });
        var service = CreateService(userId);

        var response = await service.SendMessage(
            new SendMessageRequest
            {
                ConversationId = conversationId.ToString(),
                Message = "hello"
            },
            _context);

        Assert.IsTrue(response.Success);
        Assert.AreEqual("hi", response.Content);
        Assert.IsNotNull(observed);
        Assert.AreEqual(userId, observed.UserId);
        Assert.AreEqual(CallerType.User, observed.Type);
    }

    [TestMethod]
    public async Task GetConversationStats_WithAssertion_UsesAssertedUser()
    {
        var userId = Guid.CreateVersion7();
        _chatService
            .Setup(s => s.GetConversationStatsAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiConversationStatsDto { TotalConversations = 3 });
        var service = CreateService(userId);

        var response = await service.GetConversationStats(
            new GetConversationStatsRequest(),
            _context);

        Assert.IsTrue(response.Success);
        Assert.AreEqual(3, response.TotalConversations);
    }

    [TestMethod]
    public async Task ListConversations_WithoutAssertion_ReturnsFailure()
    {
        var service = CreateService(userId: null);

        var response = await service.ListConversations(new ListConversationsRequest(), _context);

        Assert.IsFalse(response.Success);
        StringAssert.Contains(response.ErrorMessage, "Authentication is required");
        _chatService.Verify(
            s => s.ListConversationsAsync(It.IsAny<CallerContext>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task SendMessageStream_WithoutAssertion_ThrowsUnauthenticated()
    {
        var service = CreateService(userId: null);

        var exception = await Assert.ThrowsExactlyAsync<RpcException>(async () =>
            await service.SendMessageStream(
                new SendMessageRequest
                {
                    ConversationId = Guid.CreateVersion7().ToString(),
                    Message = "hello"
                },
                new FakeServerStreamWriter(),
                _context));

        Assert.AreEqual(StatusCode.Unauthenticated, exception.StatusCode);
    }

    [TestMethod]
    public async Task GetOllamaHealth_WithoutAssertion_ThrowsUnauthenticated()
    {
        var service = CreateService(userId: null);

        var exception = await Assert.ThrowsExactlyAsync<RpcException>(
            () => service.GetOllamaHealth(new GetOllamaHealthRequest(), _context));

        Assert.AreEqual(StatusCode.Unauthenticated, exception.StatusCode);
    }

    [TestMethod]
    public async Task GetSettings_WithoutAssertion_ReturnsFailure()
    {
        var service = CreateService(userId: null);

        var response = await service.GetSettings(new GetSettingsRequest(), _context);

        Assert.IsFalse(response.Success);
        StringAssert.Contains(response.ErrorMessage, "Authentication is required");
    }

    private AiGrpcService CreateService(Guid? userId)
    {
        var accessor = new Mock<IModuleUserAssertionAccessor>();
        accessor.Setup(a => a.GetCurrentUserId()).Returns(userId);
        return new AiGrpcService(
            _chatService.Object,
            _settingsProvider.Object,
            _ollamaClient.Object,
            accessor.Object,
            NullLogger<AiGrpcService>.Instance);
    }

    private sealed class FakeServerCallContext : ServerCallContext
    {
        protected override string MethodCore => "test";

        protected override string HostCore => "localhost";

        protected override string PeerCore => "test";

        protected override DateTime DeadlineCore => DateTime.MaxValue;

        protected override Metadata RequestHeadersCore => [];

        protected override CancellationToken CancellationTokenCore => CancellationToken.None;

        protected override Metadata ResponseTrailersCore => [];

        protected override Status StatusCore { get => Status.DefaultSuccess; set { } }

        protected override WriteOptions? WriteOptionsCore { get => null; set { } }

        protected override AuthContext AuthContextCore => new("test", []);

        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options)
            => throw new NotSupportedException();

        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders) => Task.CompletedTask;
    }

    private sealed class FakeServerStreamWriter : IServerStreamWriter<MessageChunk>
    {
        public WriteOptions? WriteOptions { get; set; }

        public Task WriteAsync(MessageChunk message) => Task.CompletedTask;
    }
}
