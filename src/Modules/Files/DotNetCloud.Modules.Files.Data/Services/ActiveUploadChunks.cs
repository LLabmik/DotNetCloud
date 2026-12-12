using System.Text.Json;
using DotNetCloud.Modules.Files.Models;
using Microsoft.EntityFrameworkCore;

namespace DotNetCloud.Modules.Files.Data.Services;

/// <summary>
/// Collects the chunk hashes named by upload sessions that are still active, so the chunk
/// garbage collectors never delete a chunk an in-flight upload is about to reference.
/// </summary>
internal static class ActiveUploadChunks
{
    /// <summary>
    /// Loads the set of chunk hashes declared by every in-progress, unexpired upload session.
    /// </summary>
    /// <param name="db">The Files database context.</param>
    /// <param name="nowUtc">The current UTC time, used for the expiry comparison.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A case-insensitive set of chunk hashes. Empty when no upload is in progress.</returns>
    public static async Task<HashSet<string>> LoadAsync(
        FilesDbContext db,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var manifests = await db.UploadSessions
            .AsNoTracking()
            .Where(s => s.Status == UploadSessionStatus.InProgress && s.ExpiresAt > nowUtc)
            .Select(s => s.ChunkManifest)
            .ToListAsync(cancellationToken);

        var hashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var manifest in manifests)
        {
            List<string>? parsed;
            try
            {
                parsed = JsonSerializer.Deserialize<List<string>>(manifest);
            }
            catch (JsonException)
            {
                // A corrupt manifest cannot name a chunk; skip it rather than fail the GC cycle.
                continue;
            }

            if (parsed is null)
            {
                continue;
            }

            foreach (var hash in parsed)
            {
                if (!string.IsNullOrWhiteSpace(hash))
                {
                    hashes.Add(hash);
                }
            }
        }

        return hashes;
    }
}
