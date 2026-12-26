using DotNetCloud.Core.DTOs.Search;
using DotNetCloud.Core.Search;
using DotNetCloud.Core.Search.Extraction.Host.Protos;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Server.Grpc.Clients;

/// <summary>
/// gRPC implementation of <see cref="IExtractionService"/> that calls the
/// out-of-process <c>dotnetcloud.extraction</c> worker over gRPC.
/// </summary>
public sealed class ExtractionGrpcClient : IExtractionService, IDisposable
{
    private readonly ModuleEndpointProvider _endpointProvider;
    private readonly Supervisor.IModuleGrpcChannelProvider _channelManager;
    private readonly ILogger<ExtractionGrpcClient> _logger;
    private readonly Lazy<GrpcChannel> _channel;
    private readonly Lazy<ExtractionService.ExtractionServiceClient> _client;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="ExtractionGrpcClient"/> class.
    /// </summary>
    public ExtractionGrpcClient(
        ModuleEndpointProvider endpointProvider,
        Supervisor.IModuleGrpcChannelProvider channelManager,
        ILogger<ExtractionGrpcClient> logger)
    {
        _endpointProvider = endpointProvider;
        _channelManager = channelManager;
        _logger = logger;
        _channel = new Lazy<GrpcChannel>(CreateChannel);
        _client = new Lazy<ExtractionService.ExtractionServiceClient>(
            () => new ExtractionService.ExtractionServiceClient(_channel.Value));
    }

    private GrpcChannel CreateChannel()
    {
        var address = _endpointProvider.GetEndpoint("dotnetcloud.extraction");
        _logger.LogDebug("ExtractionGrpcClient connecting to {Address}", address);
        // Managed channel: it attaches the supervisor-issued credential the module host requires.
        return _channelManager.GetOrCreateChannel("dotnetcloud.extraction", address);
    }

    /// <inheritdoc />
    public async Task<ExtractedContent?> ExtractAsync(byte[] content, string mimeType, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);

        var request = new ExtractRequest
        {
            Content = Google.Protobuf.ByteString.CopyFrom(content),
            MimeType = mimeType ?? string.Empty
        };

        try
        {
            var response = await _client.Value
                .ExtractAsync(request, cancellationToken: cancellationToken)
                .ResponseAsync
                .ConfigureAwait(false);

            if (!response.Success)
            {
                _logger.LogWarning("Extraction worker failed for MIME type {MimeType}: {Error}",
                    mimeType, response.ErrorMessage);
                return null;
            }

            return new ExtractedContent
            {
                Text = response.Text,
                Metadata = new Dictionary<string, string>(response.Metadata)
            };
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "ExtractionGrpcClient.ExtractAsync failed for MIME type {MimeType}", mimeType);
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<ExtractedSheet?> ExtractSheetAsync(
        byte[] content,
        string mimeType,
        string? sheetName = null,
        int fromRow = 1,
        int maxRows = 50,
        int maxColumns = 30,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);

        var request = new ExtractSheetRequest
        {
            Content = Google.Protobuf.ByteString.CopyFrom(content),
            MimeType = mimeType ?? string.Empty,
            SheetName = sheetName ?? string.Empty,
            FromRow = fromRow,
            MaxRows = maxRows,
            MaxColumns = maxColumns
        };

        try
        {
            var response = await _client.Value
                .ExtractSheetAsync(request, cancellationToken: cancellationToken)
                .ResponseAsync
                .ConfigureAwait(false);

            if (!response.Success)
            {
                _logger.LogWarning("Extraction worker sheet extract failed for MIME type {MimeType}: {Error}",
                    mimeType, response.ErrorMessage);
                return null;
            }

            return new ExtractedSheet
            {
                SheetNames = response.SheetNames.ToArray(),
                SheetName = string.IsNullOrEmpty(response.SheetName) ? null : response.SheetName,
                TotalRows = response.TotalRows,
                Rows = response.Rows
                    .Select(row => new ExtractedSheetRow(row.RowNumber, row.Cells.ToArray()))
                    .ToArray()
            };
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "ExtractionGrpcClient.ExtractSheetAsync failed for MIME type {MimeType}", mimeType);
            return null;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // The channel belongs to GrpcChannelManager and is shared, so there is nothing to release.
        if (_disposed) return;
        _disposed = true;
    }
}
