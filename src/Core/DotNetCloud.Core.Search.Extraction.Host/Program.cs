using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Core.Search.Extraction;
using DotNetCloud.Core.Search.Extraction.Extractors;
using DotNetCloud.Core.Search.Extraction.Host.Services;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using IContentExtractor = DotNetCloud.Core.Capabilities.IContentExtractor;

var builder = WebApplication.CreateBuilder(args);

// Bind the endpoint the supervisor assigned: a Unix socket, a named pipe or loopback TCP.
DotNetCloud.Core.Grpc.ModuleGrpcEndpointBinding.ConfigureModuleGrpcEndpoint(builder);

// --- Services ---

// Content extraction service + all extractors (parser libraries live only in this process)
builder.Services.AddSingleton<ContentExtractionService>();
builder.Services.AddSingleton<IContentExtractor, PlainTextExtractor>();
builder.Services.AddSingleton<IContentExtractor, MarkdownContentExtractor>();
builder.Services.AddSingleton<IContentExtractor, HtmlContentExtractor>();
builder.Services.AddSingleton<IContentExtractor, RtfContentExtractor>();
builder.Services.AddSingleton<IContentExtractor, PdfContentExtractor>();
builder.Services.AddSingleton<IContentExtractor, DocxContentExtractor>();
builder.Services.AddSingleton<IContentExtractor, XlsxContentExtractor>();
builder.Services.AddSingleton<IContentExtractor, PptxContentExtractor>();
builder.Services.AddSingleton<IContentExtractor, OdfContentExtractor>();
builder.Services.AddSingleton<IContentExtractor, XlsContentExtractor>();

// gRPC
// Extract requests carry the whole file content as one protobuf message, so the framework default
// of 4 MB rejects any file above ~4 MB.
builder.Services.AddGrpc(options =>
{
    options.MaxReceiveMessageSize = GrpcMessageLimits.MaxMessageSize;
    options.MaxSendMessageSize = GrpcMessageLimits.MaxMessageSize;
    options.Interceptors.Add<DotNetCloud.Core.Grpc.ModulePeerAuthenticationInterceptor>();
});

// Health checks
builder.Services.AddHealthChecks()
    .AddCheck<ExtractionHealthCheck>("extraction_worker");

var app = builder.Build();

// Adopt the core-signed end-user assertion before anything can call back into the core.
app.UseModuleUserAssertion();

// Map gRPC services
app.MapGrpcService<ExtractionGrpcService>();
app.MapGrpcService<ExtractionLifecycleService>();

// Health check endpoint
app.MapHealthChecks("/health");

// Minimal info endpoint
app.MapGet("/", () => Results.Ok(new
{
    module = "dotnetcloud.extraction",
    version = "1.0.0",
    status = "running"
}));

app.Run();

/// <summary>Entry point marker for WebApplicationFactory in integration tests.</summary>
public partial class Program;
