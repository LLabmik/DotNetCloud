using DotNetCloud.Core.Grpc.Lifecycle;
using DotNetCloud.Core.Server.Supervisor;
using Grpc.Core;

namespace DotNetCloud.Core.Server.Tests.Supervisor;

/// <summary>
/// Guards the Initialize → Start handshake the supervisor drives against a freshly spawned module
/// host. A host that is never initialized answers every health probe with <c>Degraded</c>
/// ("module is not initialized"), which makes <c>/health/ready</c> fail for the whole platform.
/// </summary>
[TestClass]
public class ModuleLifecycleHandshakeTests
{
    private static readonly CallOptions Options = new(deadline: DateTime.UtcNow.AddSeconds(5));

    [TestMethod]
    public async Task InitializeAndStartAsync_ModuleAccepts_InitializesThenStarts()
    {
        var invoker = new RecordingCallInvoker(
            new InitializeResponse { Success = true },
            new StartResponse { Success = true });
        var client = new ModuleLifecycle.ModuleLifecycleClient(invoker);
        var configuration = new Dictionary<string, string> { ["storage_path"] = "/data/files" };

        var result = await ModuleLifecycleHandshake.InitializeAndStartAsync(
            client,
            "dotnetcloud.files",
            configuration,
            ["IStorageProvider", "IUserDirectory"],
            "http://localhost:5000",
            Options,
            CancellationToken.None);

        Assert.IsTrue(result.Success);
        Assert.IsNull(result.Error);
        CollectionAssert.AreEqual(new[] { "Initialize", "Start" }, invoker.Calls);

        var initialize = invoker.LastInitializeRequest;
        Assert.IsNotNull(initialize);
        Assert.AreEqual("dotnetcloud.files", initialize.ModuleId);
        Assert.AreEqual("http://localhost:5000", initialize.CoreEndpoint);
        Assert.AreEqual("/data/files", initialize.Configuration["storage_path"]);
        CollectionAssert.AreEqual(
            new[] { "IStorageProvider", "IUserDirectory" },
            initialize.GrantedCapabilities.ToArray());
    }

    [TestMethod]
    public async Task InitializeAndStartAsync_ModuleRejectsInitialize_DoesNotSendStart()
    {
        var invoker = new RecordingCallInvoker(
            new InitializeResponse { Success = false, ErrorMessage = "Missing IEventBus" });
        var client = new ModuleLifecycle.ModuleLifecycleClient(invoker);

        var result = await ModuleLifecycleHandshake.InitializeAndStartAsync(
            client, "dotnetcloud.music", null, null, null, Options, CancellationToken.None);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Missing IEventBus", result.Error);
        CollectionAssert.AreEqual(new[] { "Initialize" }, invoker.Calls);
    }

    [TestMethod]
    public async Task InitializeAndStartAsync_ModuleRejectsStart_ReportsTheModuleError()
    {
        var invoker = new RecordingCallInvoker(
            new InitializeResponse { Success = true },
            new StartResponse { Success = false, ErrorMessage = "Module must be initialized before starting." });
        var client = new ModuleLifecycle.ModuleLifecycleClient(invoker);

        var result = await ModuleLifecycleHandshake.InitializeAndStartAsync(
            client, "dotnetcloud.notes", null, null, null, Options, CancellationToken.None);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Module must be initialized before starting.", result.Error);
        CollectionAssert.AreEqual(new[] { "Initialize", "Start" }, invoker.Calls);
    }

    [TestMethod]
    public async Task InitializeAndStartAsync_RpcFailure_ReportsTheStatusDetail()
    {
        var invoker = new RecordingCallInvoker(
            new RpcException(new Status(StatusCode.Unavailable, "connection refused")));
        var client = new ModuleLifecycle.ModuleLifecycleClient(invoker);

        var result = await ModuleLifecycleHandshake.InitializeAndStartAsync(
            client, "dotnetcloud.calendar", null, null, null, Options, CancellationToken.None);

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Error, "connection refused");
        CollectionAssert.AreEqual(new[] { "Initialize" }, invoker.Calls);
    }

    [TestMethod]
    public async Task InitializeAndStartAsync_RejectionWithoutMessage_ReturnsGenericError()
    {
        var invoker = new RecordingCallInvoker(new InitializeResponse { Success = false });
        var client = new ModuleLifecycle.ModuleLifecycleClient(invoker);

        var result = await ModuleLifecycleHandshake.InitializeAndStartAsync(
            client, "dotnetcloud.about", null, null, null, Options, CancellationToken.None);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Module rejected initialization.", result.Error);
    }

    /// <summary>
    /// Records the calls the generated client makes and answers them with canned responses
    /// (or throws the queued exception) in order.
    /// </summary>
    private sealed class RecordingCallInvoker : CallInvoker
    {
        private readonly Queue<object> _responses;

        public RecordingCallInvoker(params object[] responses) => _responses = new Queue<object>(responses);

        public List<string> Calls { get; } = [];

        public InitializeRequest? LastInitializeRequest { get; private set; }

        public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method,
            string? host,
            CallOptions options,
            TRequest request)
        {
            Calls.Add(method.Name);

            if (request is InitializeRequest initializeRequest)
            {
                LastInitializeRequest = initializeRequest;
            }

            var response = _responses.Count > 0
                ? _responses.Dequeue()
                : throw new InvalidOperationException($"No response queued for {method.Name}.");

            if (response is Exception exception)
            {
                throw exception;
            }

            return new AsyncUnaryCall<TResponse>(
                Task.FromResult((TResponse)response),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => new Metadata(),
                () => { });
        }

        public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method,
            string? host,
            CallOptions options,
            TRequest request) => throw new NotSupportedException();

        public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method,
            string? host,
            CallOptions options) => throw new NotSupportedException();

        public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method,
            string? host,
            CallOptions options) => throw new NotSupportedException();

        public override TResponse BlockingUnaryCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method,
            string? host,
            CallOptions options,
            TRequest request) => throw new NotSupportedException();
    }
}
