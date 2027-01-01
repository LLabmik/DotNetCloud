namespace DotNetCloud.Core.Grpc;

/// <summary>
/// Shared gRPC message-size ceilings for traffic that carries file content between clients,
/// the core and module hosts.
/// </summary>
/// <remarks>
/// The largest producer is the client's content-defined chunking, which yields chunks of up to
/// 16 MB and sends each one as a single protobuf message (<c>bytes chunk_data</c>) through the
/// client-streaming upload RPC. Every hop forwards that message unary, so the ASP.NET Core gRPC
/// default of 4 MB rejects anything above ~4 MB, and a 16 MB chunk plus envelope overhead
/// exceeds a 16 MB limit too. All gRPC endpoints and channels in the upload chain therefore use
/// this ceiling: 16 MB chunk + 4 MB headroom.
/// </remarks>
public static class GrpcMessageLimits
{
    /// <summary>
    /// Maximum size, in bytes, of a gRPC message accepted or sent on the file-content hops
    /// (20 MB).
    /// </summary>
    public const int MaxMessageSize = 20 * 1024 * 1024;
}
