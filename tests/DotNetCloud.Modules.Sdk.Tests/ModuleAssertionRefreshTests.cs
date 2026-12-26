using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Modules.Sdk.Api;
using Google.Protobuf;
using Grpc.Net.Client;
using ModuleApiV1 = DotNetCloud.Core.Grpc.ModuleApi.V1;

namespace DotNetCloud.Modules.Sdk.Tests;

/// <summary>
/// Tests for the module-side user-assertion renewal: a due token is renewed once per holder before
/// the call is sent, the fresh token is attached, and a failed renewal never downgrades to module
/// scope.
/// </summary>
[TestClass]
[DoNotParallelize]
public class ModuleAssertionRefreshTests
{
    private const string ModuleId = "dotnetcloud.ai";
    private static readonly Guid UserId = Guid.CreateVersion7();

    [TestMethod]
    public async Task DueForRenewal_RenewsOnceAndAttachesTheFreshToken()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var now = DateTimeOffset.UtcNow;
        var expiring = Mint(key, now.AddSeconds(5));
        var fresh = Mint(key, now.AddMinutes(10));

        var renewalCount = 0;
        var callTokens = new List<string?>();
        var handler = new GrpcHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/RenewUserAssertion", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref renewalCount);
                var body = ReadFrame<ModuleApiV1.RenewUserAssertionRequest>(request);
                Assert.AreEqual(expiring, body.Assertion, "The renewal must present the current token.");
                return Grpc(new ModuleApiV1.RenewUserAssertionResponse { Success = true, Assertion = fresh });
            }

            callTokens.Add(Header(request, ModuleIdentityMetadata.UserAssertionHeader));
            return Grpc(CurrentUser());
        });

        using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = handler,
            DisposeHttpClient = false,
        });
        using var client = new DncModuleApiClient(new ModuleEnvironment(ModuleId, "http://localhost"), channel);

        ModuleUserAssertionHolder? holder;
        using (ModuleUserAssertionContext.Set(expiring))
        {
            holder = ModuleUserAssertionContext.Holder;
            var user = await client.GetCurrentUserAsync();
            Assert.AreEqual(UserId.ToString(), user.UserId);
        }

        Assert.AreEqual(1, renewalCount);
        Assert.HasCount(1, callTokens);
        Assert.AreEqual(fresh, callTokens[0], "The call must carry the renewed token.");
        Assert.IsNotNull(holder);
        Assert.AreEqual(fresh, holder!.Token, "The holder must be updated for subsequent calls.");
    }

    [TestMethod]
    public async Task NotDueForRenewal_DoesNotRenew()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var now = DateTimeOffset.UtcNow;
        var token = Mint(key, now.AddMinutes(10));

        var renewalCount = 0;
        var handler = new GrpcHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/RenewUserAssertion", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref renewalCount);
                return Grpc(new ModuleApiV1.RenewUserAssertionResponse { Success = true, Assertion = token });
            }

            return Grpc(CurrentUser());
        });

        using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = handler,
            DisposeHttpClient = false,
        });
        using var client = new DncModuleApiClient(new ModuleEnvironment(ModuleId, "http://localhost"), channel);
        using (ModuleUserAssertionContext.Set(token))
        {
            await client.GetCurrentUserAsync();
        }

        Assert.AreEqual(0, renewalCount);
    }

    [TestMethod]
    public async Task FailedRenewal_KeepsTheCurrentTokenAndNeverDowngradesToModuleScope()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var now = DateTimeOffset.UtcNow;
        var expiring = Mint(key, now.AddSeconds(5));

        var renewalCount = 0;
        var callTokens = new List<string?>();
        var handler = new GrpcHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/RenewUserAssertion", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref renewalCount);
                return GrpcError();
            }

            callTokens.Add(Header(request, ModuleIdentityMetadata.UserAssertionHeader));
            return Grpc(CurrentUser());
        });

        using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = handler,
            DisposeHttpClient = false,
        });
        using var client = new DncModuleApiClient(new ModuleEnvironment(ModuleId, "http://localhost"), channel);
        ModuleUserAssertionHolder? holder;
        using (ModuleUserAssertionContext.Set(expiring))
        {
            holder = ModuleUserAssertionContext.Holder;
            await client.GetCurrentUserAsync();
        }

        Assert.AreEqual(1, renewalCount);
        Assert.HasCount(1, callTokens);
        Assert.AreEqual(expiring, callTokens[0], "A failed renewal must not drop or replace the user assertion.");
        Assert.AreEqual(expiring, holder!.Token);
    }

    [TestMethod]
    public async Task ConcurrentCalls_DueForRenewal_RenewOnce()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var now = DateTimeOffset.UtcNow;
        var expiring = Mint(key, now.AddSeconds(5));
        var fresh = Mint(key, now.AddMinutes(10));

        var renewalCount = 0;
        var renewalStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRenewal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new GrpcHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/RenewUserAssertion", StringComparison.Ordinal))
            {
                if (Interlocked.Increment(ref renewalCount) == 1)
                {
                    renewalStarted.TrySetResult();
                    releaseRenewal.Task.Wait(TimeSpan.FromSeconds(5));
                }

                return Grpc(new ModuleApiV1.RenewUserAssertionResponse { Success = true, Assertion = fresh });
            }

            return Grpc(CurrentUser());
        });

        using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = handler,
            DisposeHttpClient = false,
        });
        using var client = new DncModuleApiClient(new ModuleEnvironment(ModuleId, "http://localhost"), channel);
        using (ModuleUserAssertionContext.Set(expiring))
        {
            var first = client.GetCurrentUserAsync();
            await renewalStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var second = client.GetCurrentUserAsync();
            releaseRenewal.TrySetResult();
            await Task.WhenAll(first, second);
        }

        Assert.AreEqual(1, renewalCount, "Concurrent calls must share one renewal.");
    }

    private static string Mint(ECDsa key, DateTimeOffset expiresAt)
    {
        var assertion = new ModuleUserAssertion
        {
            UserId = UserId,
            Audience = ModuleId,
            Operation = "ui",
            IssuedAtUnixSeconds = DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds(),
            ExpiresAtUnixSeconds = expiresAt.ToUnixTimeSeconds(),
            Id = Guid.CreateVersion7(),
        };

        return ModuleUserAssertions.Sign(assertion, key);
    }

    private static ModuleApiV1.GetCurrentUserContextResponse CurrentUser() => new()
    {
        UserId = UserId.ToString(),
        DisplayName = "Test User",
        Email = "test@example.com",
        Locale = "en-US",
        Timezone = "UTC",
    };

    private static string? Header(HttpRequestMessage request, string name) =>
        request.Headers.TryGetValues(name, out var values) ? string.Join(",", values) : null;

    private static T ReadFrame<T>(HttpRequestMessage request)
        where T : IMessage<T>, new()
    {
        var bytes = request.Content!.ReadAsByteArrayAsync().GetAwaiter().GetResult();
        var length = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(1, 4));
        var payload = bytes.AsSpan(5, length).ToArray();
        var parser = new MessageParser<T>(() => new T());
        return parser.ParseFrom(payload);
    }

    private static HttpResponseMessage Grpc(IMessage message)
    {
        var body = new byte[5 + message.CalculateSize()];
        BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(1, 4), message.CalculateSize());
        message.WriteTo(body.AsSpan(5));

        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Version = HttpVersion.Version20,
            Content = new ByteArrayContent(body),
        };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");
        response.TrailingHeaders.Add("grpc-status", "0");
        return response;
    }

    private static HttpResponseMessage GrpcError()
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Version = HttpVersion.Version20,
            Content = new ByteArrayContent([]),
        };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");
        response.TrailingHeaders.Add("grpc-status", "16");
        response.TrailingHeaders.Add("grpc-message", "assertion renewal refused");
        return response;
    }

    private sealed class GrpcHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public GrpcHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) => _responder = responder;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_responder(request));
    }
}
