using DotNetCloud.Core.DTOs;

namespace DotNetCloud.UI.Web.Client.Services;

/// <summary>
/// Outcome of asking the server to fetch and verify a package the store lists, without installing it.
/// </summary>
/// <remarks>
/// <see cref="Error"/> carries the server's reason when no review was produced (the store is
/// unreachable, the index does not list that version, or the cache directory is not writable), so the
/// admin page can show the real cause instead of a generic failure message.
/// </remarks>
/// <param name="Review">The verification findings, or <see langword="null"/> when the fetch failed.</param>
/// <param name="Error">The server's failure message, or <see langword="null"/> when a review was produced.</param>
public sealed record ModuleStoreInspectResult(ModulePackageReviewDto? Review, string? Error);
