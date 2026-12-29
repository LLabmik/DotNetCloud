using DotNetCloud.Modules.Files.Host.Protos;
using DotNetCloud.Core.Server.Grpc.Clients;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Logging;
using System.Linq;

namespace DotNetCloud.Core.Server.Grpc.Services;

/// <summary>
/// gRPC service that exposes FilesService to desktop/mobile clients.
/// Delegates upload streaming to the Files module host via gRPC unary calls.
/// </summary>
public sealed class FilesUploadStreamService : FilesService.FilesServiceBase
{
    /// <summary>
    /// The HTTP path of the client-streaming upload RPC (<c>dotnetcloud.files.FilesService/UploadFileStream</c>).
    /// </summary>
    public const string UploadStreamPath = "/dotnetcloud.files.FilesService/UploadFileStream";

    private readonly ModuleEndpointProvider _endpointProvider;
    private readonly Supervisor.IModuleGrpcChannelProvider _channelManager;
    private readonly ILogger<FilesUploadStreamService> _logger;

    public FilesUploadStreamService(
        ModuleEndpointProvider endpointProvider,
        Supervisor.IModuleGrpcChannelProvider channelManager,
        ILogger<FilesUploadStreamService> logger)
    {
        _endpointProvider = endpointProvider;
        _channelManager = channelManager;
        _logger = logger;
    }

    public override async Task<UploadFileStreamResponse> UploadFileStream(
        IAsyncStreamReader<UploadFileStreamRequest> requestStream,
        ServerCallContext context)
    {
        InitiateUploadResponse? session = null;
        InitiateUploadRequest? metadata = null;
        FilesService.FilesServiceClient? client = null;
        GrpcChannel? channel = null;

        try
        {
            var address = _endpointProvider.GetEndpoint("dotnetcloud.files");
            // The managed channel attaches the supervisor-issued credential the Files host now
            // requires. It is owned by the manager, so it must not be disposed here.
            channel = _channelManager.GetOrCreateChannel("dotnetcloud.files", address);
            client = new FilesService.FilesServiceClient(channel);

            // Forward the Bearer token from the incoming gRPC context to the downstream
            // Files module host so it can authenticate the caller independently.
            var authHeader = context.GetHttpContext().Request.Headers["Authorization"].FirstOrDefault();
            var downstreamHeaders = new Metadata();
            if (!string.IsNullOrEmpty(authHeader))
            {
                downstreamHeaders.Add("Authorization", authHeader);
            }

            await foreach (var msg in requestStream.ReadAllAsync(context.CancellationToken))
            {
                switch (msg.PayloadCase)
                {
                    case UploadFileStreamRequest.PayloadOneofCase.Metadata:
                        if (session is not null)
                        {
                            return new UploadFileStreamResponse
                            {
                                Success = false,
                                ErrorMessage = "Metadata already received. Stream must start with metadata exactly once."
                            };
                        }

                        metadata = msg.Metadata;

                        // Extract user ID from JWT in gRPC auth header.
                        var userId = GetUserIdFromContext(context);
                        if (userId is null)
                        {
                            return new UploadFileStreamResponse
                            {
                                Success = false,
                                ErrorMessage = "Authentication required."
                            };
                        }
                        metadata.UserId = userId;

                        session = await client.InitiateUploadAsync(
                            metadata,
                            downstreamHeaders,
                            DateTime.UtcNow.Add(TimeSpan.FromSeconds(30)),
                            context.CancellationToken);

                        if (!session.Success)
                        {
                            return new UploadFileStreamResponse
                            {
                                Success = false,
                                ErrorMessage = session.ErrorMessage
                            };
                        }

                        _logger.LogInformation(
                            "UploadFileStream session {SessionId} initiated for {FileName}",
                            session.SessionId, metadata.FileName);
                        break;

                    case UploadFileStreamRequest.PayloadOneofCase.Chunk:
                        if (session is null)
                        {
                            return new UploadFileStreamResponse
                            {
                                Success = false,
                                ErrorMessage = "Chunk received before metadata. Send metadata first."
                            };
                        }

                        var chunkReq = msg.Chunk;
                        chunkReq.SessionId = session.SessionId;

                        var chunkResp = await client.UploadChunkAsync(
                            chunkReq,
                            downstreamHeaders,
                            DateTime.UtcNow.Add(TimeSpan.FromSeconds(30)),
                            context.CancellationToken);

                        if (!chunkResp.Success)
                        {
                            return new UploadFileStreamResponse
                            {
                                Success = false,
                                ErrorMessage = chunkResp.ErrorMessage
                            };
                        }
                        break;

                    default:
                        return new UploadFileStreamResponse
                        {
                            Success = false,
                            ErrorMessage = "Unknown payload type in stream."
                        };
                }
            }

            if (session is null || metadata is null)
            {
                return new UploadFileStreamResponse
                {
                    Success = false,
                    ErrorMessage = "No metadata received before stream ended."
                };
            }

            var completeResp = await client.CompleteUploadAsync(
                new CompleteUploadRequest
                {
                    SessionId = session.SessionId,
                    UserId = metadata.UserId
                },
                downstreamHeaders,
                DateTime.UtcNow.Add(TimeSpan.FromMinutes(5)),
                context.CancellationToken);

            if (!completeResp.Success)
            {
                return new UploadFileStreamResponse
                {
                    Success = false,
                    ErrorMessage = completeResp.ErrorMessage,
                    SessionId = session.SessionId
                };
            }

            _logger.LogInformation(
                "UploadFileStream session {SessionId} completed. Node {NodeId}",
                session.SessionId, completeResp.Node.Id);

            return new UploadFileStreamResponse
            {
                Success = true,
                Node = completeResp.Node,
                SessionId = session.SessionId
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "UploadFileStream failed");
            return new UploadFileStreamResponse
            {
                Success = false,
                ErrorMessage = $"Upload failed: {ex.Message}"
            };
        }
    }

    // Unimplemented RPCs return Unavailable so clients don't call them through this proxy.
    // All other FilesService RPCs go through YARP REST API (unchanged).

    private static readonly Status UnavailableStatus = new(StatusCode.Unavailable, "Use REST API or dedicated gRPC endpoint.");

    public override Task<CreateFolderResponse> CreateFolder(CreateFolderRequest request, ServerCallContext context)
        => ThrowUnavailable<CreateFolderResponse>();

    public override Task<ListNodesResponse> ListNodes(ListNodesRequest request, ServerCallContext context)
        => ThrowUnavailable<ListNodesResponse>();

    public override Task<GetNodeResponse> GetNode(GetNodeRequest request, ServerCallContext context)
        => ThrowUnavailable<GetNodeResponse>();

    public override Task<RenameNodeResponse> RenameNode(RenameNodeRequest request, ServerCallContext context)
        => ThrowUnavailable<RenameNodeResponse>();

    public override Task<MoveNodeResponse> MoveNode(MoveNodeRequest request, ServerCallContext context)
        => ThrowUnavailable<MoveNodeResponse>();

    public override Task<CopyNodeResponse> CopyNode(CopyNodeRequest request, ServerCallContext context)
        => ThrowUnavailable<CopyNodeResponse>();

    public override Task<DeleteNodeResponse> DeleteNode(DeleteNodeRequest request, ServerCallContext context)
        => ThrowUnavailable<DeleteNodeResponse>();

    public override Task<ListTrashResponse> ListTrash(ListTrashRequest request, ServerCallContext context)
        => ThrowUnavailable<ListTrashResponse>();

    public override Task<RestoreNodeResponse> RestoreNode(RestoreNodeRequest request, ServerCallContext context)
        => ThrowUnavailable<RestoreNodeResponse>();

    public override Task<PurgeNodeResponse> PurgeNode(PurgeNodeRequest request, ServerCallContext context)
        => ThrowUnavailable<PurgeNodeResponse>();

    public override Task<EmptyTrashResponse> EmptyTrash(EmptyTrashRequest request, ServerCallContext context)
        => ThrowUnavailable<EmptyTrashResponse>();

    public override Task<InitiateUploadResponse> InitiateUpload(InitiateUploadRequest request, ServerCallContext context)
        => ThrowUnavailable<InitiateUploadResponse>();

    public override Task<UploadChunkResponse> UploadChunk(UploadChunkRequest request, ServerCallContext context)
        => ThrowUnavailable<UploadChunkResponse>();

    public override Task<CompleteUploadResponse> CompleteUpload(CompleteUploadRequest request, ServerCallContext context)
        => ThrowUnavailable<CompleteUploadResponse>();

    public override Task DownloadFile(DownloadFileRequest request, IServerStreamWriter<DownloadFileResponse> responseStream, ServerCallContext context)
        => throw new RpcException(UnavailableStatus);

    public override Task<ListVersionsResponse> ListVersions(ListVersionsRequest request, ServerCallContext context)
        => ThrowUnavailable<ListVersionsResponse>();

    public override Task<RestoreVersionResponse> RestoreVersion(RestoreVersionRequest request, ServerCallContext context)
        => ThrowUnavailable<RestoreVersionResponse>();

    public override Task<CreateShareResponse> CreateShare(CreateShareRequest request, ServerCallContext context)
        => ThrowUnavailable<CreateShareResponse>();

    public override Task<ListSharesResponse> ListShares(ListSharesRequest request, ServerCallContext context)
        => ThrowUnavailable<ListSharesResponse>();

    public override Task<RevokeShareResponse> RevokeShare(RevokeShareRequest request, ServerCallContext context)
        => ThrowUnavailable<RevokeShareResponse>();

    public override Task<GetQuotaResponse> GetQuota(GetQuotaRequest request, ServerCallContext context)
        => ThrowUnavailable<GetQuotaResponse>();

    public override Task<ToggleFavoriteResponse> ToggleFavorite(ToggleFavoriteRequest request, ServerCallContext context)
        => ThrowUnavailable<ToggleFavoriteResponse>();

    public override Task GetSearchableDocuments(GetSearchableDocumentsRequest request, IServerStreamWriter<SearchableDocument> responseStream, ServerCallContext context)
        => throw new RpcException(UnavailableStatus);

    public override Task<SearchableDocumentResponse> GetSearchableDocument(GetSearchableDocumentRequest request, ServerCallContext context)
        => ThrowUnavailable<SearchableDocumentResponse>();

    public override Task<ScanMediaFoldersResponse> ScanMediaFolders(ScanMediaFoldersRequest request, ServerCallContext context)
        => ThrowUnavailable<ScanMediaFoldersResponse>();

    private static Task<T> ThrowUnavailable<T>()
    {
        throw new RpcException(UnavailableStatus);
    }

    private string? GetUserIdFromContext(ServerCallContext context)
    {
        // Use the already-authenticated HttpContext.User to extract the user ID.
        // The UseAuthentication() middleware has already decrypted the JWE token
        // and populated the User principal with claims. Do NOT manually parse the
        // JWT — tokens are JWE (encrypted) and JwtSecurityTokenHandler.ReadJwtToken()
        // cannot read inner claims from encrypted tokens.
        var httpContext = context.GetHttpContext();

        return httpContext.User?.FindFirst("sub")?.Value
            ?? httpContext.User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
    }
}
