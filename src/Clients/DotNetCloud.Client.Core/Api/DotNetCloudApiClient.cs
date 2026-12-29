using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DotNetCloud.Client.Core.Auth;
using DotNetCloud.Modules.Files.Host.Protos;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Client.Core.Api;

/// <summary>
/// HTTP implementation of <see cref="IDotNetCloudApiClient"/> with retry and rate-limit handling.
/// </summary>
public sealed class DotNetCloudApiClient : IDotNetCloudApiClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const int MaxRetries = 3;
    private const int BaseDelayMs = 500;
    private const int MaxRateLimitDelaySeconds = 60;

    /// <summary>Fraction of rate-limit budget below which we pre-emptively throttle.</summary>
    private const double RateLimitPreemptThreshold = 0.2;

    private readonly HttpClient _http;
    private readonly ILogger<DotNetCloudApiClient> _logger;
    private static ILogger<DotNetCloudApiClient>? _staticLogger;

    /// <summary>Per-endpoint rate-limit budget tracking for proactive throttling.</summary>
    private readonly ConcurrentDictionary<string, RateLimitBudget> _rateBudgets = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Access token injected per-request.</summary>
    public string? AccessToken { get; set; }

    /// <summary>Initializes a new instance of <see cref="DotNetCloudApiClient"/>.</summary>
    public DotNetCloudApiClient(HttpClient httpClient, ILogger<DotNetCloudApiClient> logger)
    {
        _http = httpClient;
        _logger = logger;
        _staticLogger = logger;
    }

    // ── Authentication ──────────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<TokenResponse> ExchangeCodeAsync(string code, string codeVerifier, string redirectUri, CancellationToken cancellationToken = default)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["code_verifier"] = codeVerifier,
            ["redirect_uri"] = redirectUri,
        };
        return await PostFormAsync<TokenResponse>("connect/token", form, withAuth: false, cancellationToken)
               ?? throw new InvalidOperationException("Empty token response.");
    }

    /// <inheritdoc/>
    public async Task<TokenResponse> RefreshTokenAsync(string refreshToken, string clientId, CancellationToken cancellationToken = default)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = clientId,
            ["refresh_token"] = refreshToken,
        };

        using var response = await SendWithRetryAsync(
            () => CreateFormRequest(HttpMethod.Post, "connect/token", form, withAuth: false),
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new HttpRequestException(
                $"Token refresh failed ({(int)response.StatusCode}): {body}",
                null,
                response.StatusCode);
        }

        return await response.Content.ReadFromJsonAsync<TokenResponse>(JsonOptions, cancellationToken)
               ?? throw new InvalidOperationException("Empty token response.");
    }

    /// <inheritdoc/>
    public async Task RevokeTokenAsync(string token, CancellationToken cancellationToken = default)
    {
        var form = new Dictionary<string, string> { ["token"] = token };
        using var response = await SendWithRetryAsync(
            () => CreateFormRequest(HttpMethod.Post, "connect/revocation", form, withAuth: false),
            cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    // ── File Operations ─────────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<IReadOnlyList<FileNodeResponse>> ListChildrenAsync(Guid? folderId, CancellationToken cancellationToken = default)
    {
        var path = folderId.HasValue
            ? $"api/v1/files?parentId={folderId}"
            : "api/v1/files";
        return await GetAsync<List<FileNodeResponse>>(path, cancellationToken) ?? [];
    }

    /// <inheritdoc/>
    public async Task<FileNodeResponse> GetNodeAsync(Guid nodeId, CancellationToken cancellationToken = default) =>
        await GetAsync<FileNodeResponse>($"api/v1/files/{nodeId}", cancellationToken)
        ?? throw new InvalidOperationException($"Node {nodeId} not found.");

    /// <inheritdoc/>
    public async Task<FileNodeResponse> CreateFolderAsync(string name, Guid? parentId, CancellationToken cancellationToken = default)
    {
        var body = new { name, parentId };
        return await PostJsonAsync<FileNodeResponse>("api/v1/files/folders", body, cancellationToken)
               ?? throw new InvalidOperationException("Server returned null for folder creation.");
    }

    /// <inheritdoc/>
    public async Task<FileNodeResponse> RenameAsync(Guid nodeId, string newName, CancellationToken cancellationToken = default)
    {
        var body = new { name = newName };
        return await PutJsonAsync<FileNodeResponse>($"api/v1/files/{nodeId}/rename", body, cancellationToken)
               ?? throw new InvalidOperationException("Server returned null for rename.");
    }

    /// <inheritdoc/>
    public async Task<FileNodeResponse> MoveAsync(Guid nodeId, Guid targetParentId, CancellationToken cancellationToken = default)
    {
        var body = new { targetParentId };
        return await PutJsonAsync<FileNodeResponse>($"api/v1/files/{nodeId}/move", body, cancellationToken)
               ?? throw new InvalidOperationException("Server returned null for move.");
    }

    /// <inheritdoc/>
    public async Task<FileNodeResponse> CopyAsync(Guid nodeId, Guid targetParentId, CancellationToken cancellationToken = default)
    {
        var body = new { targetParentId };
        return await PostJsonAsync<FileNodeResponse>($"api/v1/files/{nodeId}/copy", body, cancellationToken)
               ?? throw new InvalidOperationException("Server returned null for copy.");
    }

    /// <inheritdoc/>
    public async Task DeleteAsync(Guid nodeId, CancellationToken cancellationToken = default)
    {
        using var response = await SendWithRetryAsync(
            () => CreateAuthenticatedRequest(HttpMethod.Delete, $"api/v1/files/{nodeId}"),
            cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    // ── Upload Operations ───────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<UploadSessionResponse> InitiateUploadAsync(
        string fileName, Guid? parentId, long totalSize, string? mimeType,
        IReadOnlyList<string> chunkHashes, IReadOnlyList<int>? chunkSizes = null,
        int? posixMode = null, string? posixOwnerHint = null, string? linkTarget = null,
        CancellationToken cancellationToken = default)
    {
        var body = new { fileName, parentId, totalSize, mimeType, chunkHashes, chunkSizes, posixMode, posixOwnerHint, linkTarget };
        using var response = await SendWithRetryAsync(
            () =>
            {
                var req = CreateAuthenticatedRequest(HttpMethod.Post, "api/v1/files/upload/initiate");
                req.Content = JsonContent.Create(body, options: JsonOptions);
                return req;
            },
            cancellationToken);

        if (response.Headers.TryGetValues("X-Path-Warning", out var vals)
            && vals.Contains("path-length-exceeds-windows-limit"))
        {
            _logger.LogWarning("upload.path_length_warning FileName={FileName} Length={Length}",
                fileName, fileName.Length);
        }

        if (response.StatusCode == HttpStatusCode.Conflict)
            await ThrowIfNameConflictAsync(response, cancellationToken);

        response.EnsureSuccessStatusCode();
        return await ReadEnvelopeDataAsync<UploadSessionResponse>(response, cancellationToken)
               ?? throw new InvalidOperationException("Server returned null for upload initiation.");
    }

    /// <summary>File extensions that are already compressed — GZip wrapping is skipped for these.</summary>
    private static readonly HashSet<string> PreCompressedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp",
        ".zip", ".gz", ".bz2", ".xz", ".7z", ".rar",
        ".mp4", ".mp3", ".mkv", ".avi", ".webm", ".flac", ".ogg",
        ".woff2",
    };

    /// <inheritdoc/>
    public async Task UploadChunkAsync(Guid sessionId, int chunkIndex, string chunkHash, Stream chunkData, CancellationToken cancellationToken = default, string? fileExtension = null)
    {
        // On 409 "hash mismatch" (server decompression not available), retry without compression.
        // On 409 "already exists" (dedup), accept and return.
        var maxAttempts = fileExtension is not null && PreCompressedExtensions.Contains(fileExtension) ? 1 : 2;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            using var request = CreateAuthenticatedRequest(HttpMethod.Put, $"api/v1/files/upload/{sessionId}/chunks/{chunkHash}");

            var skipCompression = attempt > 1;
            if (!skipCompression)
                skipCompression = fileExtension is not null && PreCompressedExtensions.Contains(fileExtension);

            chunkData.Position = 0;
            Stream contentStream;
            if (skipCompression)
            {
                contentStream = chunkData;
            }
            else
            {
                var compressedMs = new MemoryStream();
                await using (var gzip = new GZipStream(compressedMs, CompressionLevel.Fastest, leaveOpen: true))
                    await chunkData.CopyToAsync(gzip, cancellationToken);
                compressedMs.Position = 0;
                contentStream = compressedMs;
            }

            request.Content = new StreamContent(contentStream);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            if (!skipCompression)
                request.Content.Headers.ContentEncoding.Add("gzip");
            request.Headers.Add("X-Chunk-Hash", chunkHash);

            using var response = await _http.SendAsync(request, cancellationToken);

            if (response.IsSuccessStatusCode)
                return;

            if (response.StatusCode == HttpStatusCode.Conflict && attempt < maxAttempts)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                if (body.Contains("hash", StringComparison.OrdinalIgnoreCase) ||
                    body.Contains("match", StringComparison.OrdinalIgnoreCase))
                {
                    _logger.LogWarning(
                        "Chunk {Hash} upload attempt {Attempt} returned 409 (hash mismatch). " +
                        "Retrying without compression.",
                        chunkHash, attempt);
                    continue;
                }

                // True dedup — server already has this chunk, treat as uploaded.
                _logger.LogDebug("Chunk {Hash} already exists on server (409 Conflict) — treating as uploaded.", chunkHash);
                return;
            }

            response.EnsureSuccessStatusCode();
        }
    }

    /// <inheritdoc/>
    public async Task<CompleteUploadResponse> CompleteUploadAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        var node = await PostJsonAsync<FileNodeResponse>($"api/v1/files/upload/{sessionId}/complete", new { }, cancellationToken)
                  ?? throw new InvalidOperationException("Server returned null for upload completion.");
        return new CompleteUploadResponse { Node = node };
    }

    /// <inheritdoc/>
    public async Task<FileNodeResponse> UploadFileStreamAsync(
        UploadStreamMetadata metadata,
        IAsyncEnumerable<UploadStreamChunk> chunks,
        CancellationToken cancellationToken = default)
    {
        var baseUrl = _http.BaseAddress?.ToString()
            ?? throw new InvalidOperationException("HttpClient.BaseAddress is null.");

        // Create a dedicated channel for gRPC streaming. Using a fresh SocketsHttpHandler
        // bypasses the CorrelationIdHandler pipeline used by REST calls. HTTP/2 is
        // required by gRPC — force it with HttpVersion and HttpVersionPolicy.
        // Auth is set as a default request header on the HttpClient (NOT as gRPC metadata)
        // because the server-side GetUserIdFromContext reads from HTTP/2 request headers,
        // not from gRPC CallOptions metadata.
        var httpHandler = new SocketsHttpHandler
        {
            EnableMultipleHttp2Connections = true,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            SslOptions = OAuthHttpClientHandlerFactory.CreatePermissiveSslOptions(),
        };
        var httpClient = new HttpClient(httpHandler, disposeHandler: true);
        if (AccessToken is not null)
        {
            httpClient.DefaultRequestHeaders.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", AccessToken);
        }
        using var channel = GrpcChannel.ForAddress(baseUrl, new GrpcChannelOptions
        {
            HttpClient = httpClient,
            DisposeHttpClient = true,
            HttpVersion = HttpVersion.Version20,
            HttpVersionPolicy = HttpVersionPolicy.RequestVersionExact,
        });

        _logger.LogInformation(
            "gRPC UploadFileStream: baseUrl={BaseUrl}, tokenPresent={TokenPresent}",
            baseUrl, AccessToken is not null);
        var client = new FilesService.FilesServiceClient(channel);
        var callOptions = new CallOptions(
            cancellationToken: cancellationToken);

        using var call = client.UploadFileStream(callOptions);

        // First message: metadata
        var initReq = new InitiateUploadRequest
        {
            FileName = metadata.FileName,
            ParentId = metadata.ParentId?.ToString() ?? string.Empty,
            TotalSize = metadata.TotalSize,
            MimeType = metadata.MimeType ?? string.Empty,
        };
        initReq.ChunkHashes.AddRange(metadata.ChunkHashes);
        if (metadata.ChunkSizes is { Count: > 0 })
            initReq.ChunkSizes.AddRange(metadata.ChunkSizes);
        if (metadata.PosixMode.HasValue)
            initReq.PosixMode = metadata.PosixMode.Value;
        if (!string.IsNullOrEmpty(metadata.PosixOwnerHint))
            initReq.PosixOwnerHint = metadata.PosixOwnerHint;

        await WriteStreamMessageAsync(call.RequestStream, new UploadFileStreamRequest
        {
            Metadata = initReq
        }, cancellationToken);

        // Stream chunks
        await foreach (var chunk in chunks.WithCancellation(cancellationToken))
        {
            await WriteStreamMessageAsync(call.RequestStream, new UploadFileStreamRequest
            {
                Chunk = new UploadChunkRequest
                {
                    ChunkHash = chunk.Hash,
                    ChunkData = Google.Protobuf.ByteString.CopyFrom(chunk.Data)
                }
            }, cancellationToken);
        }

        await call.RequestStream.CompleteAsync();

        var response = await call.ResponseAsync;

        if (!response.Success)
        {
            throw new InvalidOperationException(
                $"Upload failed: {response.ErrorMessage}");
        }

        return new FileNodeResponse
        {
            Id = Guid.TryParse(response.Node.Id, out var id) ? id : Guid.Empty,
            Name = response.Node.Name,
            NodeType = response.Node.NodeType,
            MimeType = string.IsNullOrEmpty(response.Node.MimeType) ? null : response.Node.MimeType,
            Size = response.Node.Size,
            ParentId = string.IsNullOrEmpty(response.Node.ParentId) ? null : Guid.Parse(response.Node.ParentId),
            OwnerId = string.IsNullOrEmpty(response.Node.OwnerId) ? Guid.Empty : Guid.Parse(response.Node.OwnerId),
            CurrentVersion = response.Node.CurrentVersion,
            ContentHash = string.IsNullOrEmpty(response.Node.ContentHash) ? null : response.Node.ContentHash,
            CreatedAt = string.IsNullOrEmpty(response.Node.CreatedAt) ? default : DateTime.Parse(response.Node.CreatedAt),
            UpdatedAt = string.IsNullOrEmpty(response.Node.UpdatedAt) ? default : DateTime.Parse(response.Node.UpdatedAt),
            PosixMode = response.Node.HasPosixMode ? response.Node.PosixMode : null,
            PosixOwnerHint = string.IsNullOrEmpty(response.Node.PosixOwnerHint) ? null : response.Node.PosixOwnerHint,
        };
    }

    /// <summary>
    /// Writes one message to the client-streaming upload and honours the cancellation token.
    /// </summary>
    /// <remarks>
    /// <c>IClientStreamWriter.WriteAsync</c> takes no token. If the server stops reading
    /// the stream (e.g. it rejected a message) the HTTP/2 flow-control window fills and the write
    /// never completes, so the caller's timeout could not unwind the upload. Racing the write
    /// against the token lets the transfer fall back to HTTP chunked upload instead of hanging;
    /// disposing the call aborts the stream.
    /// </remarks>
    private static async Task WriteStreamMessageAsync(
        IClientStreamWriter<UploadFileStreamRequest> requestStream,
        UploadFileStreamRequest message,
        CancellationToken cancellationToken)
    {
        await requestStream.WriteAsync(message).WaitAsync(cancellationToken);
    }

    private Metadata GetGrpcHeaders()
    {
        var headers = new Metadata();
        if (AccessToken is not null)
            headers.Add("Authorization", $"Bearer {AccessToken}");
        return headers;
    }

    // ── Download Operations ─────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<Stream> DownloadAsync(Guid nodeId, CancellationToken cancellationToken = default)
    {
        var response = await SendWithRetryAsync(
            () => CreateAuthenticatedRequest(HttpMethod.Get, $"api/v1/files/{nodeId}/download"),
            cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStreamAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<Stream> DownloadVersionAsync(Guid nodeId, int versionNumber, CancellationToken cancellationToken = default)
    {
        var response = await SendWithRetryAsync(
            () => CreateAuthenticatedRequest(HttpMethod.Get, $"api/v1/files/{nodeId}/download?version={versionNumber}"),
            cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStreamAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<Stream> DownloadChunkByHashAsync(string chunkHash, bool useConditional = true, CancellationToken cancellationToken = default)
    {
        var response = await SendWithRetryAsync(
            () =>
            {
                var req = CreateAuthenticatedRequest(HttpMethod.Get, $"api/v1/files/chunks/{chunkHash}");
                if (useConditional)
                    req.Headers.IfNoneMatch.Add(new EntityTagHeaderValue($"\"{chunkHash}\""));
                return req;
            },
            cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotModified)
        {
            response.Dispose();
            return Stream.Null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStreamAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<ChunkManifestResponse> GetChunkManifestAsync(Guid nodeId, CancellationToken cancellationToken = default)
    {
        // Server returns IReadOnlyList<string> (chunk hashes only), not an object.
        var hashes = await GetAsync<List<string>>($"api/v1/files/{nodeId}/chunks", cancellationToken) ?? [];

        // The chunks endpoint does not include the total file size. Fetch the node
        // metadata to populate TotalSize for accurate transfer progress. Best-effort:
        // if the node cannot be fetched, leave TotalSize at 0 (UI shows "unknown").
        long totalSize = 0;
        try
        {
            var node = await GetNodeAsync(nodeId, cancellationToken);
            totalSize = node.Size;
        }
        catch
        {
            totalSize = 0;
        }

        return new ChunkManifestResponse
        {
            TotalSize = totalSize,
            Chunks = hashes.Select((h, i) => new ChunkManifestEntry { Index = i, Hash = h }).ToList(),
        };
    }

    // ── Sync Operations ─────────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<IReadOnlyList<SyncChangeResponse>> GetChangesSinceAsync(DateTime since, Guid? folderId, CancellationToken cancellationToken = default)
    {
        var query = $"since={Uri.EscapeDataString(since.ToString("O"))}";
        if (folderId.HasValue)
            query += $"&folderId={folderId}";
        return await GetAsync<List<SyncChangeResponse>>($"api/v1/files/sync/changes?{query}", cancellationToken) ?? [];
    }

    /// <inheritdoc/>
    public async Task<PagedSyncChangesResponse> GetChangesSinceAsync(string? cursor, int limit = 500, Guid? folderId = null, CancellationToken cancellationToken = default)
    {
        var query = $"limit={limit}";
        if (cursor is not null)
            query += $"&cursor={Uri.EscapeDataString(cursor)}";
        if (folderId.HasValue)
            query += $"&folderId={folderId}";

        var path = $"api/v1/files/sync/changes?{query}";
        using var response = await SendWithRetryAsync(
            () => CreateAuthenticatedRequest(HttpMethod.Get, path),
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var errBody = await response.Content.ReadAsStringAsync(cancellationToken);
            _logger.LogError("HTTP {Status} on GET {Path}. Body: {Body}",
                (int)response.StatusCode, path, errBody);
        }
        response.EnsureSuccessStatusCode();

        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        using var doc = JsonDocument.Parse(responseBody);

        // Extract envelope data if present
        JsonElement payload = doc.RootElement;
        if (doc.RootElement.ValueKind == JsonValueKind.Object &&
            doc.RootElement.TryGetProperty("data", out var dataProp))
        {
            payload = dataProp;
        }

        // New cursor-based format: data is an object { changes, nextCursor, hasMore }
        if (payload.ValueKind == JsonValueKind.Object)
        {
            return payload.Deserialize<PagedSyncChangesResponse>(JsonOptions)
                   ?? new PagedSyncChangesResponse { Changes = [] };
        }

        // Legacy format: data is a flat array of change DTOs
        if (payload.ValueKind == JsonValueKind.Array)
        {
            var changes = payload.Deserialize<List<SyncChangeResponse>>(JsonOptions) ?? [];
            return new PagedSyncChangesResponse { Changes = changes, HasMore = false };
        }

        return new PagedSyncChangesResponse { Changes = [] };
    }

    /// <inheritdoc/>
    public async Task<SyncTreeNodeResponse> GetFolderTreeAsync(Guid? folderId, CancellationToken cancellationToken = default)
    {
        var path = folderId.HasValue
            ? $"api/v1/files/sync/tree?folderId={folderId}"
            : "api/v1/files/sync/tree";
        return await GetAsync<SyncTreeNodeResponse>(path, cancellationToken)
               ?? new SyncTreeNodeResponse { NodeId = Guid.Empty, Name = "root", NodeType = "Folder" };
    }

    /// <inheritdoc/>
    public async Task<ReconcileResponse> ReconcileAsync(Guid? folderId, IReadOnlyList<ClientNodeEntry> clientNodes, CancellationToken cancellationToken = default)
    {
        var body = new { folderId, clientNodes };
        return await PostJsonAsync<ReconcileResponse>("api/v1/files/sync/reconcile", body, cancellationToken)
               ?? new ReconcileResponse();
    }

    /// <inheritdoc/>
    public async Task AcknowledgeCursorAsync(Guid deviceId, long acknowledgedSequence, CancellationToken cancellationToken = default)
    {
        var body = new { deviceId, acknowledgedSequence };
        await PostJsonAsync<object>("api/v1/files/sync/ack", body, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<DeviceCursorResponse?> GetDeviceCursorAsync(Guid deviceId, CancellationToken cancellationToken = default)
    {
        return await GetAsync<DeviceCursorResponse>($"api/v1/files/sync/device-cursor?deviceId={deviceId}", cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<SyncFolderRegistrationResponse>> ListSyncFoldersAsync(CancellationToken cancellationToken = default)
    {
        return await GetAsync<List<SyncFolderRegistrationResponse>>("api/v1/files/sync/folders", cancellationToken) ?? [];
    }

    /// <inheritdoc/>
    public async Task<SyncFolderRegistrationResponse?> RegisterSyncFolderAsync(Guid remoteFolderNodeId, CancellationToken cancellationToken = default)
    {
        return await PostJsonAsync<SyncFolderRegistrationResponse>("api/v1/files/sync/folders", new { remoteFolderNodeId }, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task DeleteSyncFolderAsync(Guid remoteFolderNodeId, CancellationToken cancellationToken = default)
    {
        using var response = await SendWithRetryAsync(
            () => CreateAuthenticatedRequest(HttpMethod.Delete, $"api/v1/files/sync/folders/{remoteFolderNodeId}"),
            cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    // ── Quota Operations ────────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<QuotaResponse> GetQuotaAsync(CancellationToken cancellationToken = default) =>
        await GetAsync<QuotaResponse>("api/v1/files/quota", cancellationToken)
        ?? new QuotaResponse { UserId = Guid.Empty };

    // ── Private Helpers ─────────────────────────────────────────────────────

    private async Task<T?> GetAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var response = await SendWithRetryAsync(
            () => CreateAuthenticatedRequest(HttpMethod.Get, path),
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var wwwAuth = response.Headers.WwwAuthenticate.ToString();
            _logger.LogError("HTTP {Status} on GET {Path}. WWW-Authenticate: {WwwAuth}. Body: {Body}",
                (int)response.StatusCode, path, wwwAuth, body);
        }
        response.EnsureSuccessStatusCode();
        return await ReadEnvelopeDataAsync<T>(response, cancellationToken);
    }

    private async Task<T?> PostJsonAsync<T>(string path, object body, CancellationToken cancellationToken)
    {
        using var response = await SendWithRetryAsync(
            () =>
            {
                var req = CreateAuthenticatedRequest(HttpMethod.Post, path);
                req.Content = JsonContent.Create(body, options: JsonOptions);
                return req;
            },
            cancellationToken);
        if (response.StatusCode == HttpStatusCode.Conflict)
            await ThrowIfNameConflictAsync(response, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await ReadEnvelopeDataAsync<T>(response, cancellationToken);
    }

    private async Task<T?> PutJsonAsync<T>(string path, object body, CancellationToken cancellationToken)
    {
        using var response = await SendWithRetryAsync(
            () =>
            {
                var req = CreateAuthenticatedRequest(HttpMethod.Put, path);
                req.Content = JsonContent.Create(body, options: JsonOptions);
                return req;
            },
            cancellationToken);
        if (response.StatusCode == HttpStatusCode.Conflict)
            await ThrowIfNameConflictAsync(response, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await ReadEnvelopeDataAsync<T>(response, cancellationToken);
    }

    private async Task<T?> PostFormAsync<T>(string path, Dictionary<string, string> form, bool withAuth, CancellationToken cancellationToken)
    {
        using var response = await SendWithRetryAsync(
            () => CreateFormRequest(HttpMethod.Post, path, form, withAuth),
            cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken);
    }

    private HttpRequestMessage CreateAuthenticatedRequest(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, path);
        if (AccessToken is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AccessToken);
        return request;
    }

    private static HttpRequestMessage CreateFormRequest(HttpMethod method, string path, Dictionary<string, string> form, bool withAuth)
    {
        var request = new HttpRequestMessage(method, path)
        {
            Content = new FormUrlEncodedContent(form),
        };
        return request;
    }

    private async Task<HttpResponseMessage> SendWithRetryAsync(
        Func<HttpRequestMessage> requestFactory,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt <= MaxRetries; attempt++)
        {
            using var request = requestFactory();
            var bucket = GetRateLimitBucket(request.RequestUri!);

            // Proactively throttle if we're near the rate limit (based on previous responses).
            if (attempt == 0 && _rateBudgets.TryGetValue(bucket, out var budget)
                && budget.Remaining <= budget.Limit * RateLimitPreemptThreshold)
            {
                var waitMs = Math.Max(50, (int)(budget.ResetIn.TotalMilliseconds * 0.5));
                _logger.LogDebug("Proactive rate-limit throttle for '{Bucket}': {Remaining}/{Limit} remaining. Waiting {WaitMs}ms.",
                    bucket, budget.Remaining, budget.Limit, waitMs);
                await Task.Delay(waitMs, cancellationToken);
            }

            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            }
            catch (Exception ex) when (attempt < MaxRetries
                && !cancellationToken.IsCancellationRequested
                && (ex is HttpRequestException or TaskCanceledException))
            {
                _logger.LogWarning(ex, "HTTP request failed (attempt {Attempt}/{Max}), retrying.", attempt + 1, MaxRetries);
                await DelayAsync(attempt, null, cancellationToken);
                continue;
            }

            // Update rate-limit budget from response headers.
            UpdateRateLimitBudget(bucket, response);

            // Handle rate limiting
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var retryAfter = ComputeRateLimitDelay(response, attempt);
                _logger.LogWarning(
                    "Rate limited (429). Waiting {DelayMs}ms before retry (attempt {Attempt}/{Max}).",
                    retryAfter.TotalMilliseconds,
                    attempt + 1,
                    MaxRetries);
                if (attempt >= MaxRetries)
                    return response;
                response.Dispose();
                await Task.Delay(retryAfter, cancellationToken);
                continue;
            }

            // Retry on 5xx (server errors) but not 4xx (client errors)
            if ((int)response.StatusCode >= 500 && attempt < MaxRetries)
            {
                _logger.LogWarning("Server error {Status} (attempt {Attempt}/{Max}), retrying.", response.StatusCode, attempt + 1, MaxRetries);
                response.Dispose();
                await DelayAsync(attempt, null, cancellationToken);
                continue;
            }

            return response;
        }

        // Unreachable, but satisfies compiler
        return await _http.SendAsync(requestFactory(), cancellationToken);
    }

    /// <summary>
    /// Reads the response body, unwrapping the server's standard envelope format
    /// (<c>{"success":true,"data":...}</c>) if present. Falls back to direct deserialization
    /// if the response is not envelope-wrapped.
    /// </summary>
    private static async Task<T?> ReadEnvelopeDataAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        _staticLogger?.LogInformation("ReadEnvelopeDataAsync<{TypeName}>: HTTP {StatusCode}, ContentType={ContentType}, BodyLength={Length}",
            typeof(T).Name, (int)response.StatusCode,
            response.Content.Headers.ContentType?.ToString() ?? "(none)",
            responseBody.Length);

        using var doc = JsonDocument.Parse(responseBody);

        if (doc.RootElement.ValueKind == JsonValueKind.Object &&
            doc.RootElement.TryGetProperty("data", out var dataProp))
        {
            return dataProp.Deserialize<T>(JsonOptions);
        }

        return doc.RootElement.Deserialize<T>(JsonOptions);
    }

    private static async Task ThrowIfNameConflictAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            using var doc = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            var root = doc.RootElement;

            // Error bodies have a flat and an enveloped shape:
            //   {"code":"NAME_CONFLICT","message":"..."}
            //   {"success":false,"error":{"code":"VALIDATION_ERROR","message":"..."}}
            if (!root.TryGetProperty("code", out var codeProp) && root.TryGetProperty("error", out var errorProp)
                && errorProp.ValueKind == JsonValueKind.Object)
            {
                root = errorProp;
                root.TryGetProperty("code", out codeProp);
            }

            var code = codeProp.ValueKind == JsonValueKind.String ? codeProp.GetString() : null;
            var message = root.TryGetProperty("message", out var msgProp) && msgProp.ValueKind == JsonValueKind.String
                ? msgProp.GetString()
                : null;

            // A duplicate name can arrive as NAME_CONFLICT or as a VALIDATION_ERROR whose message
            // says the node already exists — both mean "pick another name or an existing folder".
            var isNameConflict = string.Equals(code, "NAME_CONFLICT", StringComparison.Ordinal)
                || (message is not null && message.Contains("already exists", StringComparison.OrdinalIgnoreCase));

            if (isNameConflict)
                throw new NameConflictException(message ?? "Name conflict.");
        }
        catch (JsonException) { /* Not a JSON body — fall through to EnsureSuccessStatusCode */ }
    }

    private static async Task DelayAsync(int attempt, TimeSpan? retryAfter, CancellationToken cancellationToken)
    {
        var delay = retryAfter ?? TimeSpan.FromMilliseconds(BaseDelayMs * Math.Pow(2, attempt));
        await Task.Delay(delay, cancellationToken);
    }

    private static TimeSpan ComputeRateLimitDelay(HttpResponseMessage response, int attempt)
    {
        var headerDelay = GetRetryAfterDelay(response);
        if (headerDelay.HasValue)
        {
            return ClampWithJitter(headerDelay.Value, maxSeconds: MaxRateLimitDelaySeconds);
        }

        // Exponential fallback when Retry-After is missing.
        var fallback = TimeSpan.FromMilliseconds(BaseDelayMs * Math.Pow(2, attempt + 1));
        return ClampWithJitter(fallback, maxSeconds: MaxRateLimitDelaySeconds);
    }

    private static TimeSpan? GetRetryAfterDelay(HttpResponseMessage response)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter is null)
            return null;

        if (retryAfter.Delta.HasValue)
            return retryAfter.Delta.Value;

        if (retryAfter.Date.HasValue)
        {
            var delta = retryAfter.Date.Value - DateTimeOffset.UtcNow;
            return delta <= TimeSpan.Zero ? TimeSpan.FromMilliseconds(BaseDelayMs) : delta;
        }

        return null;
    }

    private static TimeSpan ClampWithJitter(TimeSpan baseDelay, int maxSeconds)
    {
        var capped = baseDelay > TimeSpan.FromSeconds(maxSeconds)
            ? TimeSpan.FromSeconds(maxSeconds)
            : baseDelay;

        // Small jitter avoids synchronized retries across multiple contexts.
        var jitterMs = Random.Shared.Next(50, 251);
        return capped + TimeSpan.FromMilliseconds(jitterMs);
    }

    // ── Proactive rate-limit tracking ───────────────────────────────────────

    /// <summary>Extracts a rate-limit bucket key from the request URI based on the API endpoint pattern.</summary>
    private static string GetRateLimitBucket(Uri requestUri)
    {
        var path = requestUri.IsAbsoluteUri ? requestUri.AbsolutePath : requestUri.OriginalString;
        // Group by endpoint category: upload/chunks, sync/changes, sync/tree, etc.
        if (path.Contains("/upload/") && path.Contains("/chunks/"))
            return "upload-chunks";
        if (path.Contains("/upload/initiate"))
            return "upload-initiate";
        if (path.Contains("/upload/") && path.Contains("/complete"))
            return "upload-complete";
        if (path.Contains("/sync/changes"))
            return "sync-changes";
        if (path.Contains("/sync/tree"))
            return "sync-tree";
        if (path.Contains("/sync/stream"))
            return "sync-stream";
        if (path.Contains("/download"))
            return "download";
        // Default bucket for other endpoints.
        return "default";
    }

    /// <summary>Parses rate-limit headers from the response and updates the budget tracker.</summary>
    private void UpdateRateLimitBudget(string bucket, HttpResponseMessage response)
    {
        if (!int.TryParse(GetHeaderValue(response, "X-RateLimit-Remaining"), out var remaining))
            return;
        if (!int.TryParse(GetHeaderValue(response, "X-RateLimit-Limit"), out var limit) || limit <= 0)
            limit = remaining > 0 ? remaining * 2 : 100; // Fallback estimate

        var resetIn = TimeSpan.FromSeconds(60); // Default window
        if (int.TryParse(GetHeaderValue(response, "X-RateLimit-Reset"), out var resetEpoch) && resetEpoch > 0)
        {
            var resetTime = DateTimeOffset.FromUnixTimeSeconds(resetEpoch);
            resetIn = resetTime - DateTimeOffset.UtcNow;
            if (resetIn <= TimeSpan.Zero)
                resetIn = TimeSpan.FromSeconds(60);
        }

        _rateBudgets[bucket] = new RateLimitBudget(limit, remaining, resetIn);
    }

    private static string? GetHeaderValue(HttpResponseMessage response, string headerName)
    {
        return response.Headers.TryGetValues(headerName, out var values) ? values.FirstOrDefault() : null;
    }

    /// <summary>Tracks remaining rate-limit budget for a specific endpoint category.</summary>
    private readonly record struct RateLimitBudget(int Limit, int Remaining, TimeSpan ResetIn);
}
