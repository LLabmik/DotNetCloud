extern alias FilesHost;

using System.Security.Cryptography;
using DotNetCloud.Integration.Tests.Infrastructure;
using FilesHost::DotNetCloud.Modules.Files.Host.Protos;
using Grpc.Core;

namespace DotNetCloud.Integration.Tests.Api;

/// <summary>
/// Integration tests for Files gRPC tenant-isolation hardening.
/// </summary>
[TestClass]
[TestCategory("Integration")]
public class FilesGrpcIsolationIntegrationTests
{
    private static FilesHostWebApplicationFactory _factory = null!;

    [ClassInitialize]
    public static void ClassInit(TestContext _)
    {
        _factory = new FilesHostWebApplicationFactory();
    }

    [ClassCleanup]
    public static void ClassCleanup()
    {
        _factory.Dispose();
    }

    [TestMethod]
    public async Task GetNode_WithoutModuleCredential_IsRejected()
    {
        // The data-plane service acts on the user id in the payload, so an anonymous caller
        // could read any user's node by naming them. The host must reject the call outright.
        var client = _factory.CreateFilesClientWithoutModuleCredential(Guid.CreateVersion7());
        var request = new GetNodeRequest
        {
            NodeId = Guid.CreateVersion7().ToString(),
            UserId = Guid.CreateVersion7().ToString(),
        };

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => client.GetNodeAsync(request).ResponseAsync);

        Assert.AreEqual(StatusCode.Unauthenticated, ex.StatusCode);
    }

    [TestMethod]
    public async Task GetNode_OtherUserCannotReadNode_ReturnsNotFound()
    {
        var ownerId = Guid.CreateVersion7();
        var otherUserId = Guid.CreateVersion7();

        var ownerClient = _factory.CreateFilesClient(ownerId);
        var createResponse = await ownerClient.CreateFolderAsync(new CreateFolderRequest
        {
            Name = "private-folder",
            UserId = ownerId.ToString(),
        });

        Assert.IsTrue(createResponse.Success, createResponse.ErrorMessage);

        var attackerClient = _factory.CreateFilesClient(otherUserId);
        var response = await attackerClient.GetNodeAsync(new GetNodeRequest
        {
            NodeId = createResponse.Node.Id,
            UserId = otherUserId.ToString(),
        });

        Assert.IsFalse(response.Found);
    }

    [TestMethod]
    public async Task GetNode_RequestUserSpoofing_IsRejected()
    {
        var ownerId = Guid.CreateVersion7();
        var attackerId = Guid.CreateVersion7();

        var ownerClient = _factory.CreateFilesClient(ownerId);
        var createResponse = await ownerClient.CreateFolderAsync(new CreateFolderRequest
        {
            Name = "owner-only",
            UserId = ownerId.ToString(),
        });

        Assert.IsTrue(createResponse.Success, createResponse.ErrorMessage);

        var attackerClient = _factory.CreateFilesClient(attackerId);
        var response = await attackerClient.GetNodeAsync(new GetNodeRequest
        {
            NodeId = createResponse.Node.Id,
            UserId = ownerId.ToString(),
        });

        Assert.IsFalse(response.Found);
    }

    [TestMethod]
    public async Task UploadChunk_DifferentAuthenticatedUser_FailsIdentityValidation()
    {
        var ownerId = Guid.CreateVersion7();
        var attackerId = Guid.CreateVersion7();
        var chunkData = new byte[] { 1, 2, 3 };
        var chunkHash = Convert.ToHexStringLower(SHA256.HashData(chunkData));

        var ownerClient = _factory.CreateFilesClient(ownerId);
        var initiateResponse = await ownerClient.InitiateUploadAsync(new InitiateUploadRequest
        {
            FileName = "secret.bin",
            TotalSize = chunkData.Length,
            MimeType = "application/octet-stream",
            UserId = ownerId.ToString(),
            ChunkHashes = { chunkHash },
        });

        Assert.IsTrue(initiateResponse.Success, initiateResponse.ErrorMessage);

        var attackerClient = _factory.CreateFilesClient(attackerId);
        var uploadResponse = await attackerClient.UploadChunkAsync(new UploadChunkRequest
        {
            SessionId = initiateResponse.SessionId,
            ChunkHash = chunkHash,
            ChunkData = Google.Protobuf.ByteString.CopyFrom(chunkData),
        });

        Assert.IsFalse(uploadResponse.Success);
        StringAssert.Contains(uploadResponse.ErrorMessage, "identity", StringComparison.OrdinalIgnoreCase);
    }

    [TestMethod]
    public async Task UploadChunk_ChunkLargerThanFourMegabytes_IsAccepted()
    {
        // Regression: the host kept the ASP.NET Core gRPC default receive limit (4 MB), so every
        // upload chunk above ~4 MB failed with ResourceExhausted. The client's CDC chunks reach
        // 16 MB, each sent as one protobuf message.
        var userId = Guid.CreateVersion7();
        var chunkData = new byte[6 * 1024 * 1024];
        Random.Shared.NextBytes(chunkData);
        var chunkHash = Convert.ToHexStringLower(SHA256.HashData(chunkData));

        var client = _factory.CreateFilesClient(userId);
        var initiateResponse = await client.InitiateUploadAsync(new InitiateUploadRequest
        {
            FileName = "large-chunk.bin",
            TotalSize = chunkData.Length,
            MimeType = "application/octet-stream",
            UserId = userId.ToString(),
            ChunkHashes = { chunkHash },
            ChunkSizes = { chunkData.Length },
        });

        Assert.IsTrue(initiateResponse.Success, initiateResponse.ErrorMessage);

        var uploadResponse = await client.UploadChunkAsync(new UploadChunkRequest
        {
            SessionId = initiateResponse.SessionId,
            ChunkHash = chunkHash,
            ChunkData = Google.Protobuf.ByteString.CopyFrom(chunkData),
        });

        Assert.IsTrue(uploadResponse.Success, uploadResponse.ErrorMessage);
    }
}
