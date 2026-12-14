// Licensed under the Apache License, Version 2.0.

#if !WINDOWS_BUILD

using System.Security.Cryptography;
using System.Text;

namespace DotNetCloud.Client.Core.Platform.Linux;

/// <summary>
/// Backing store for files-on-demand content (hydrated downloads and edits made through the
/// mount).
/// </summary>
/// <remarks>
/// The store MUST live outside the FUSE mount. A FUSE callback that calls <c>File.*</c> or
/// <c>Directory.*</c> on a path inside its own mount re-enters the kernel, which queues a request
/// back to the same (single-threaded) daemon — every <c>ls</c>, <c>stat</c> or read then blocks
/// forever in <c>request_wait_answer</c>.
/// </remarks>
public sealed class VfsContentStore
{
    private readonly string _root;

    /// <summary>Initializes a new content store rooted at <paramref name="root"/>.</summary>
    public VfsContentStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
        Directory.CreateDirectory(_root);
    }

    /// <summary>Gets the absolute root directory of the store.</summary>
    public string Root => _root;

    /// <summary>
    /// Resolves the backing file for a sync path and optional server node id. Files that have a
    /// node id are keyed by it; not-yet-uploaded files are keyed by a hash of their path.
    /// </summary>
    public string Resolve(string localPath, Guid nodeId)
    {
        var key = nodeId != Guid.Empty
            ? nodeId.ToString("N")
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(localPath))).ToLowerInvariant();

        return GuardContainment(Path.Combine(_root, key));
    }

    /// <summary>Returns the content for a file, or <see langword="null"/> when it is not cached.</summary>
    public byte[]? TryRead(string localPath, Guid nodeId)
    {
        var path = Resolve(localPath, nodeId);
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

    /// <summary>Returns the cached content length, or <see langword="null"/> when not cached.</summary>
    public long? TryGetLength(string localPath, Guid nodeId)
    {
        var path = Resolve(localPath, nodeId);
        return File.Exists(path) ? new FileInfo(path).Length : null;
    }

    /// <summary>Writes content atomically into the store.</summary>
    public void Write(string localPath, Guid nodeId, byte[] data)
    {
        var target = Resolve(localPath, nodeId);
        var temp = GuardContainment(target + ".dnctmp");
        try
        {
            File.WriteAllBytes(temp, data);
            File.Move(temp, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); }
                catch (IOException) { /* best effort */ }
                catch (UnauthorizedAccessException) { /* best effort */ }
            }
        }
    }

    /// <summary>Deletes cached content for a file, if present.</summary>
    public void Delete(string localPath, Guid nodeId)
    {
        var path = Resolve(localPath, nodeId);
        if (!File.Exists(path))
            return;

        try { File.Delete(path); }
        catch (IOException) { /* best effort */ }
        catch (UnauthorizedAccessException) { /* best effort */ }
    }

    /// <summary>Moves cached content when a file is renamed inside the mount.</summary>
    public void Move(string fromLocalPath, string toLocalPath, Guid nodeId)
    {
        var from = Resolve(fromLocalPath, nodeId);
        var to = Resolve(toLocalPath, nodeId);
        if (string.Equals(from, to, StringComparison.Ordinal) || !File.Exists(from))
            return;

        File.Move(from, to, overwrite: true);
    }

    /// <summary>
    /// Resolves a candidate path and rejects anything that escapes the store root. Uses
    /// <see cref="Path.GetFullPath(string)"/> plus a non-weak prefix comparison as required by the
    /// repository's path-injection rules.
    /// </summary>
    private string GuardContainment(string candidate)
    {
        var full = Path.GetFullPath(candidate);
        var rootPrefix = _root.EndsWith(Path.DirectorySeparatorChar)
            ? _root
            : _root + Path.DirectorySeparatorChar;

        if (!string.Equals(full, _root, StringComparison.Ordinal)
            && full.IndexOf(rootPrefix, StringComparison.Ordinal) != 0)
        {
            throw new InvalidOperationException("Content path escapes the content store root.");
        }

        return full;
    }
}

#endif
