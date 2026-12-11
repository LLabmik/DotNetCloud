using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using DotNetCloud.Core.DTOs;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Client.Core.Services;

/// <summary>
/// Client-side update service that queries the server's update API endpoint
/// and falls back to GitHub Releases when the server is unreachable.
/// </summary>
public sealed class ClientUpdateService : IClientUpdateService
{
    private const string GitHubReleasesUrl = "https://api.github.com/repos/LLabmik/DotNetCloud/releases";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly ILogger<ClientUpdateService> _logger;
    private readonly string _currentVersion;
    private readonly string _platform;

    /// <inheritdoc/>
    public event EventHandler<UpdateCheckResult>? UpdateAvailable;

    /// <summary>Initializes a new <see cref="ClientUpdateService"/>.</summary>
    public ClientUpdateService(HttpClient httpClient, ILogger<ClientUpdateService> logger)
    {
        _http = httpClient;
        _logger = logger;
        _currentVersion = GetCurrentVersion();
        _platform = GetCurrentPlatform();
    }

    /// <inheritdoc/>
    public async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
    {
        // Try the server endpoint first.
        if (_http.BaseAddress is not null)
        {
            try
            {
                var result = await CheckViaServerAsync(ct);
                if (result is not null)
                {
                    if (result.IsUpdateAvailable)
                        UpdateAvailable?.Invoke(this, result);
                    return result;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Server update check failed; falling back to GitHub.");
            }
        }

        // Fallback: hit GitHub directly.
        try
        {
            var result = await CheckViaGitHubAsync(ct);
            if (result.IsUpdateAvailable)
                UpdateAvailable?.Invoke(this, result);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "GitHub fallback update check also failed.");
            return new UpdateCheckResult
            {
                IsUpdateAvailable = false,
                CurrentVersion = _currentVersion,
                LatestVersion = _currentVersion,
            };
        }
    }

    /// <inheritdoc/>
    public async Task<string> DownloadUpdateAsync(
        ReleaseAsset asset,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        var tempDir = Path.Combine(
            Path.GetTempPath(),
            "DotNetCloud",
            "updates");

        // Adapt the legacy 0.0–1.0 reporter to the detailed progress model.
        IProgress<DownloadProgress>? adapted = null;
        if (progress is not null)
        {
            adapted = new Progress<DownloadProgress>(p => progress.Report(p.Percent));
        }

        var result = await DownloadCoreAsync(asset, tempDir, adapted, ct);
        return result.FilePath;
    }

    /// <inheritdoc/>
    public Task<DownloadedUpdate> DownloadUpdateAsync(
        ReleaseAsset asset,
        string destinationDirectory,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        return DownloadCoreAsync(asset, destinationDirectory, progress, ct);
    }

    private async Task<DownloadedUpdate> DownloadCoreAsync(
        ReleaseAsset asset,
        string destinationDirectory,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentException.ThrowIfNullOrWhiteSpace(asset.DownloadUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);

        Directory.CreateDirectory(destinationDirectory);

        var safeName = SanitizeFileName(asset.Name);
        var destPath = Path.Combine(destinationDirectory, safeName);

        _logger.LogInformation("Downloading update asset {Name} ({Size} bytes) to {Dest}.",
            asset.Name, asset.Size, destPath);

        using var response = await _http.GetAsync(asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength ?? asset.Size;
        long bytesRead = 0;
        var stopwatch = Stopwatch.StartNew();

        try
        {
            await using var contentStream = await response.Content.ReadAsStreamAsync(ct);
            await using var fileStream = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

            var buffer = new byte[81920];
            int read;
            while ((read = await contentStream.ReadAsync(buffer, ct)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                bytesRead += read;

                if (progress is not null)
                {
                    progress.Report(new DownloadProgress
                    {
                        BytesDownloaded = bytesRead,
                        TotalBytes = totalBytes > 0 ? totalBytes : null,
                        Percent = totalBytes > 0 ? (double)bytesRead / totalBytes : 0.0,
                        BytesPerSecond = bytesRead / Math.Max(stopwatch.Elapsed.TotalSeconds, 0.001),
                    });
                }
            }
        }
        catch
        {
            TryDeleteFile(destPath);
            throw;
        }

        stopwatch.Stop();

        if (progress is not null)
        {
            progress.Report(new DownloadProgress
            {
                BytesDownloaded = bytesRead,
                TotalBytes = bytesRead,
                Percent = 1.0,
                BytesPerSecond = bytesRead / Math.Max(stopwatch.Elapsed.TotalSeconds, 0.001),
            });
        }

        _logger.LogInformation("Download complete: {Path} ({Bytes} bytes).", destPath, bytesRead);

        string verifiedHash;
        try
        {
            verifiedHash = await VerifyChecksumAsync(asset, destPath, ct);
        }
        catch
        {
            TryDeleteFile(destPath);
            throw;
        }

        // Sidecar for the apply step: the file is user-writable and is reopened minutes later, so
        // the hash must travel with it instead of being trusted from download time.
        await File.WriteAllTextAsync(destPath + ".sha256", verifiedHash, ct);

        return new DownloadedUpdate
        {
            FilePath = destPath,
            FileName = safeName,
            SizeBytes = bytesRead,
            Sha256Verified = true,
        };
    }

    /// <inheritdoc/>
    public async Task ApplyUpdateAsync(string downloadPath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(downloadPath);

        if (!File.Exists(downloadPath))
            throw new FileNotFoundException("Downloaded update file not found.", downloadPath);

        // Re-verify immediately before handing an elevated helper a directory to copy. Anything
        // that rewrote the archive after download is caught here.
        var sidecarPath = downloadPath + ".sha256";
        if (!File.Exists(sidecarPath))
            throw new InvalidOperationException(
                "Refusing to apply an update that has no recorded checksum.");

        var expectedHash = (await File.ReadAllTextAsync(sidecarPath, ct)).Trim();
        await using (var verifyStream = File.OpenRead(downloadPath))
        {
            var actualHash = Convert.ToHexString(await SHA256.HashDataAsync(verifyStream, ct)).ToLowerInvariant();
            if (!string.Equals(actualHash, expectedHash, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    "Refusing to apply an update whose file changed after it was verified.");
        }

        var installDir = AppContext.BaseDirectory;
        _logger.LogInformation("Applying update from {Path} to {InstallDir}.", downloadPath, installDir);

        if (OperatingSystem.IsLinux())
        {
            await ApplyUpdateLinuxAsync(downloadPath, installDir, ct);
        }
        else if (OperatingSystem.IsWindows())
        {
            await ApplyUpdateWindowsAsync(downloadPath, installDir, ct);
        }
        else
        {
            _logger.LogWarning("Update apply not implemented for the current platform.");
        }
    }

    private async Task ApplyUpdateLinuxAsync(string archivePath, string installDir, CancellationToken ct)
    {
        // Stage 1: extract the tarball to a temp directory.
        var extractDir = Path.Combine(
            Path.GetTempPath(),
            "DotNetCloud",
            "updates",
            "extract-" + Guid.CreateVersion7().ToString("N"));
        Directory.CreateDirectory(extractDir);

        _logger.LogInformation("Extracting tarball to {ExtractDir}...", extractDir);

        var tarStartInfo = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "tar",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        tarStartInfo.ArgumentList.Add("xzf");
        tarStartInfo.ArgumentList.Add(archivePath);
        tarStartInfo.ArgumentList.Add("-C");
        tarStartInfo.ArgumentList.Add(extractDir);

        var process = new System.Diagnostics.Process { StartInfo = tarStartInfo };
        process.Start();
        await process.WaitForExitAsync(ct);
        if (process.ExitCode != 0)
        {
            var error = await process.StandardError.ReadToEndAsync(ct);
            throw new InvalidOperationException($"Failed to extract update archive (exit code {process.ExitCode}): {error}");
        }

        // Validate extracted paths to prevent zip slip / path traversal attacks
        ValidateNoZipSlip(extractDir);

        // Stage 2: locate the payload directory.
        // Expected structure: {extractDir}/linux-x64/payload/SyncTray/
        var payloadDir = FindPayloadDirectory(extractDir);
        if (payloadDir is null)
        {
            throw new InvalidOperationException(
                "Could not locate payload directory in the update archive.");
        }

        // Stage 3: write the updater script.
        //
        // The official Linux installer places the client in a root-owned
        // directory (/opt/dotnetcloud-desktop-client), so the payload copy is
        // escalated via pkexec/sudo when the install directory is not writable
        // by the current user. The previous script copied as the unprivileged
        // user — that copy failed silently and the script then exec'd the
        // UNCHANGED old binary, which is why the "previous version" kept
        // running after clicking "Restart to Update".
        //
        // The script also waits for this process to fully exit before touching
        // the install directory. The client holds a single-instance file lock
        // (see Program.cs), so replacing and relaunching while it is still
        // alive made the new instance quit immediately ("already running") and
        // left the old version in control.
        var updateDir = Path.Combine(Path.GetTempPath(), "DotNetCloud", "updates");
        Directory.CreateDirectory(updateDir);
        var scriptPath = Path.Combine(updateDir, "apply-" + Guid.CreateVersion7().ToString("N") + ".sh");
        var logPath = Path.Combine(updateDir, "apply-" + Guid.CreateVersion7().ToString("N") + ".log");

        var scriptContent = BuildLinuxApplyScript(
            Environment.ProcessId,
            payloadDir,
            installDir,
            logPath);

        await File.WriteAllTextAsync(scriptPath, scriptContent, ct);

        // Set execute permission on Linux only.
        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(scriptPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }

        _logger.LogInformation("Linux updater script created at {ScriptPath}; updater log at {LogPath}.",
            scriptPath, logPath);

        // Stage 4: launch the updater script and exit the current process.
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = scriptPath,
            UseShellExecute = true,
            CreateNoWindow = true,
        });

        // Signal the UI/ caller to exit gracefully.
        _logger.LogInformation("Updater launched. Requesting application shutdown.");
    }

    /// <summary>
    /// Builds the self-contained bash updater used to apply a Linux client update.
    /// </summary>
    /// <remarks>
    /// The script runs detached from the client. It waits for the client process
    /// (identified by <paramref name="appPid"/>) to exit, replaces the payload in
    /// <paramref name="installDir"/> — escalating the copy via pkexec when that
    /// directory is root-owned, which is the case for the official
    /// <c>/opt/dotnetcloud-desktop-client</c> installs — and then relaunches the
    /// client in the current user's desktop session. Errors are written to
    /// <paramref name="logPath"/> and surfaced with <c>notify-send</c> instead of
    /// silently relaunching the previous version.
    /// </remarks>
    /// <param name="appPid">PID of the running client that must exit before replacement.</param>
    /// <param name="payloadDir">Extracted payload directory containing the new binaries.</param>
    /// <param name="installDir">Install directory that receives the payload.</param>
    /// <param name="logPath">Path of the updater log file.</param>
    /// <returns>The updater bash script content.</returns>
    internal static string BuildLinuxApplyScript(
        int appPid,
        string payloadDir,
        string installDir,
        string logPath)
    {
        const string binName = "dotnetcloud-sync-tray";
        var appBin = Path.Combine(installDir, binName);

        // Normalize to LF: bash treats a trailing \r as part of the token, so a
        // script built on a CRLF checkout (raw string literal inherits the
        // source file's line endings) would fail to parse on Linux.
        return LinuxApplyScriptTemplate
            .Replace("@@APP_PID@@", appPid.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Replace("@@PAYLOAD@@", ShellQuote(payloadDir))
            .Replace("@@INSTALL@@", ShellQuote(installDir))
            .Replace("@@APP_BIN@@", ShellQuote(appBin))
            .Replace("@@BIN_NAME@@", ShellQuote(binName))
            .Replace("@@LOG_FILE@@", ShellQuote(logPath))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    /// <summary>Renders <paramref name="value"/> as a single-quoted bash literal.</summary>
    /// <param name="value">The path/value to quote.</param>
    /// <returns>A bash-safe single-quoted string literal.</returns>
    private static string ShellQuote(string value)
        => "'" + value.Replace("'", "'\\''") + "'";

    private const string LinuxApplyScriptTemplate = """
        #!/usr/bin/env bash
        # Auto-generated updater for the DotNetCloud SyncTray (Linux).
        #
        # Replaces the running install and relaunches the client. Runs detached
        # from the client process. Root-owned system installs (e.g. the official
        # /opt installer) need an elevated copy, requested through pkexec
        # (PolicyKit) so the desktop session can prompt for the admin password.
        set -u

        APP_PID=@@APP_PID@@
        PAYLOAD=@@PAYLOAD@@
        INSTALL=@@INSTALL@@
        APP_BIN=@@APP_BIN@@
        BIN_NAME=@@BIN_NAME@@
        LOG_FILE=@@LOG_FILE@@

        log() {
            local line="[$(date '+%Y-%m-%d %H:%M:%S')] $*"
            echo "$line"
            if [[ -n "${LOG_FILE:-}" ]]; then
                echo "$line" >> "$LOG_FILE" 2>/dev/null || true
            fi
        }

        notify_failure() {
            # Best effort: surfaces an error even after the client has exited.
            if command -v notify-send >/dev/null 2>&1; then
                notify-send --app-name="DotNetCloud Sync" "Update failed" "$1" 2>/dev/null || true
            fi
        }

        log "Linux update apply started (waiting on PID $APP_PID)."

        # 1) Wait for the running client to fully exit. It holds the single-
        #    instance file lock and may still be flushing sync state; replacing
        #    files while it is alive made the relaunched instance quit
        #    ("already running") and left the old version in control. Wait for
        #    the real exit instead of a fixed sleep so shutdown can finish at
        #    its own pace.
        if [[ "$APP_PID" =~ ^[0-9]+$ ]]; then
            waited=0
            while kill -0 "$APP_PID" 2>/dev/null; do
                if (( waited >= 300 )); then
                    log "ERROR: timed out waiting for PID $APP_PID to exit."
                    notify_failure "The client did not shut down in time. Quit it and start it again to finish the update."
                    exit 1
                fi
                sleep 0.2
                waited=$((waited + 1))
            done
            log "Previous client instance (PID $APP_PID) exited."
        fi

        # 2) Copy the new payload over the install directory.
        copy_payload() {
            if [[ -w "$INSTALL" ]]; then
                # Per-user / development install: replace directly.
                log "Install directory is user-writable; copying payload directly."
                cp -rf -- "$PAYLOAD/." "$INSTALL/" || return 1
                chmod 0755 "$APP_BIN" 2>/dev/null || true
                return 0
            fi

            # System install (root-owned, e.g. /opt). Escalate ONLY the copy so
            # the client is relaunched as the current user with its desktop
            # session. Paths travel through the environment to avoid
            # shell-quoting issues.
            if command -v pkexec >/dev/null 2>&1; then
                log "Install directory is root-owned; requesting elevated copy via pkexec."
                pkexec env DNC_PAYLOAD="$PAYLOAD" DNC_INSTALL="$INSTALL" DNC_BIN="$BIN_NAME" \
                    bash -c 'cp -rf -- "$DNC_PAYLOAD/." "$DNC_INSTALL/" && chmod 0755 "$DNC_INSTALL/$DNC_BIN"' \
                    || return 1
                return 0
            fi
            if command -v sudo >/dev/null 2>&1; then
                log "Install directory is root-owned; requesting elevated copy via sudo."
                sudo -n env DNC_PAYLOAD="$PAYLOAD" DNC_INSTALL="$INSTALL" DNC_BIN="$BIN_NAME" \
                    bash -c 'cp -rf -- "$DNC_PAYLOAD/." "$DNC_INSTALL/" && chmod 0755 "$DNC_INSTALL/$DNC_BIN"' \
                    || return 1
                return 0
            fi

            log "ERROR: install directory is root-owned but neither pkexec nor sudo is available."
            return 1
        }

        if ! copy_payload; then
            log "ERROR: failed to copy updated files into $INSTALL."
            notify_failure "Could not install the update into $INSTALL. The client was not restarted; start it manually to keep using the previous version."
            exit 1
        fi
        log "Payload copied into $INSTALL."

        # 3) Relaunch the updated client, detached from this helper so it
        #    survives the script exiting.
        log "Relaunching $APP_BIN."
        nohup "$APP_BIN" >/dev/null 2>&1 &
        log "Relaunch initiated (PID $!)."
        exit 0
        """;

    private static string? FindPayloadDirectory(string extractDir)
    {
        // Walk into the extracted tree to find the payload directory.
        // Expected: {extractDir}/linux-x64/payload/SyncTray/
        // or any path ending in /payload/SyncTray or containing the binary.
        foreach (var dir in Directory.EnumerateDirectories(extractDir, "*", SearchOption.AllDirectories))
        {
            var dirName = Path.GetFileName(dir);
            if (string.Equals(dirName, "SyncTray", StringComparison.OrdinalIgnoreCase))
            {
                var parentDir = Path.GetFileName(Path.GetDirectoryName(dir));
                if (string.Equals(parentDir, "payload", StringComparison.OrdinalIgnoreCase))
                {
                    return dir;
                }
            }

            // Direct match: the binary is directly inside.
            if (File.Exists(Path.Combine(dir, "dotnetcloud-sync-tray")) ||
                File.Exists(Path.Combine(dir, "dotnetcloud-sync-tray.exe")))
            {
                return dir;
            }
        }
        return null;
    }

    private static string? LocateUpdaterHelper(string payloadDir, string installDir)
    {
        const string helperName = "dotnetcloud-updater.exe";

        var payloadCandidate = Path.Combine(payloadDir, helperName);
        if (File.Exists(payloadCandidate))
            return payloadCandidate;

        var installCandidate = Path.Combine(installDir, helperName);
        if (File.Exists(installCandidate))
            return installCandidate;

        // Fall back to a recursive search of the extracted payload tree.
        foreach (var file in Directory.EnumerateFiles(payloadDir, helperName, SearchOption.AllDirectories))
        {
            return file;
        }

        return null;
    }

    private static string SanitizeFileName(string fileName)
    {
        var name = Path.GetFileName(fileName);
        return string.IsNullOrWhiteSpace(name) ? "dotnetcloud-update" : name;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex)
        {
            // Best-effort cleanup; never mask the original download error.
            System.Diagnostics.Debug.WriteLine($"Failed to delete partial download {path}: {ex.Message}");
        }
    }

    /// <summary>
    /// Validates that no extracted file escapes the extraction directory (zip slip / path traversal protection).
    /// </summary>
    /// <param name="extractDir">The root extraction directory.</param>
    /// <exception cref="InvalidOperationException">Thrown if a file is found outside the extraction directory.</exception>
    private static void ValidateNoZipSlip(string extractDir)
    {
        var fullExtractDir = Path.GetFullPath(extractDir);
        foreach (var file in Directory.EnumerateFiles(fullExtractDir, "*", SearchOption.AllDirectories))
        {
            var fullPath = Path.GetFullPath(file);
            var relative = Path.GetRelativePath(fullExtractDir, fullPath);
            if (relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
                Path.IsPathRooted(relative))
            {
                throw new InvalidOperationException(
                    $"Zip slip detected: archive entry at '{relative}' escapes the extraction directory.");
            }
        }
    }

    private async Task ApplyUpdateWindowsAsync(string archivePath, string installDir, CancellationToken ct)
    {
        // Stage 1: extract the zip archive to a temp directory.
        var extractDir = Path.Combine(
            Path.GetTempPath(),
            "DotNetCloud",
            "updates",
            "extract-" + Guid.CreateVersion7().ToString("N"));
        Directory.CreateDirectory(extractDir);

        _logger.LogInformation("Extracting zip archive to {ExtractDir}...", extractDir);

        await Task.Run(() => ZipFile.ExtractToDirectory(archivePath, extractDir, overwriteFiles: true), ct);

        ValidateNoZipSlip(extractDir);

        // Stage 2: locate the payload directory.
        // Expected structure: {extractDir}/win-x64/payload/SyncTray/
        var payloadDir = FindPayloadDirectory(extractDir);
        if (payloadDir is null)
        {
            throw new InvalidOperationException(
                "Could not locate payload directory in the update archive.");
        }

        // Stage 3: locate the updater helper and copy it to a stable temp location
        // so it is not replaced while it runs.
        var helperPath = LocateUpdaterHelper(payloadDir, installDir);
        if (helperPath is null)
        {
            throw new InvalidOperationException(
                "Could not locate the updater helper executable (dotnetcloud-updater.exe).");
        }

        var helperTemp = Path.Combine(
            Path.GetTempPath(),
            "DotNetCloud",
            "updates",
            "dotnetcloud-updater-" + Guid.CreateVersion7().ToString("N") + ".exe");
        File.Copy(helperPath, helperTemp, overwrite: true);

        // Stage 4: launch the updater helper. It waits for this process to exit,
        // copies the new files over the install directory, and relaunches the app.
        var targetExe = Path.Combine(installDir, "dotnetcloud-sync-tray.exe");

        var startInfo = new ProcessStartInfo
        {
            FileName = helperTemp,
            UseShellExecute = true,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("--pid");
        startInfo.ArgumentList.Add(Environment.ProcessId.ToString());
        startInfo.ArgumentList.Add("--source");
        startInfo.ArgumentList.Add(payloadDir);
        startInfo.ArgumentList.Add("--target");
        startInfo.ArgumentList.Add(installDir);
        startInfo.ArgumentList.Add("--exe");
        startInfo.ArgumentList.Add(targetExe);

        Process.Start(startInfo);
        _logger.LogInformation(
            "Windows updater helper launched ({Helper}) — awaiting application shutdown.",
            helperTemp);
    }

    // ── Private helpers ───────────────────────────────────────────────────

    private async Task<UpdateCheckResult?> CheckViaServerAsync(CancellationToken ct)
    {
        var url = $"api/v1/core/updates/check?currentVersion={Uri.EscapeDataString(_currentVersion)}";
        using var response = await _http.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();

        // The server wraps in { success: true, data: {...} }.
        using var doc = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);

        if (doc.RootElement.TryGetProperty("data", out var data))
        {
            return data.Deserialize<UpdateCheckResult>(JsonOptions);
        }

        // Unwrapped response (direct DTO).
        return doc.RootElement.Deserialize<UpdateCheckResult>(JsonOptions);
    }

    private async Task<UpdateCheckResult> CheckViaGitHubAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, GitHubReleasesUrl + "?per_page=1");
        request.Headers.UserAgent.ParseAdd("DotNetCloud-Client/1.0");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");

        using var response = await _http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();

        var releases = await response.Content.ReadFromJsonAsync<JsonElement[]>(JsonOptions, ct);
        if (releases is null || releases.Length == 0)
        {
            return new UpdateCheckResult
            {
                IsUpdateAvailable = false,
                CurrentVersion = _currentVersion,
                LatestVersion = _currentVersion,
            };
        }

        var latest = releases[0];
        var tagName = latest.GetProperty("tag_name").GetString() ?? "";
        var latestVersion = NormalizeVersion(tagName);
        var isNewer = IsNewerVersion(_currentVersion, latestVersion);

        var assets = new List<ReleaseAsset>();
        if (latest.TryGetProperty("assets", out var assetsEl))
        {
            foreach (var a in assetsEl.EnumerateArray())
            {
                assets.Add(new ReleaseAsset
                {
                    Name = a.GetProperty("name").GetString() ?? "",
                    DownloadUrl = a.GetProperty("browser_download_url").GetString() ?? "",
                    Size = a.TryGetProperty("size", out var sz) ? sz.GetInt64() : 0,
                    ContentType = a.TryGetProperty("content_type", out var ct2) ? ct2.GetString() : null,
                    Platform = InferPlatform(a.GetProperty("name").GetString() ?? ""),
                    Sha256Checksum = a.TryGetProperty("digest", out var digest) && digest.ValueKind == JsonValueKind.String
                        ? digest.GetString()
                        : null,
                });
            }
        }

        return new UpdateCheckResult
        {
            IsUpdateAvailable = isNewer,
            CurrentVersion = _currentVersion,
            LatestVersion = latestVersion,
            ReleaseUrl = latest.TryGetProperty("html_url", out var url) ? url.GetString() : null,
            ReleaseNotes = latest.TryGetProperty("body", out var body) ? body.GetString() : null,
            PublishedAt = latest.TryGetProperty("published_at", out var pub) && pub.TryGetDateTimeOffset(out var dt) ? dt : null,
            Assets = assets,
        };
    }

    private async Task<string> VerifyChecksumAsync(ReleaseAsset asset, string filePath, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(asset.Sha256Checksum))
        {
            // Fail closed. An update that cannot be verified must not be installed, especially by
            // the elevated helper this client launches.
            throw new InvalidOperationException(
                $"No SHA-256 checksum is published for {asset.Name}; refusing to use an unverifiable update.");
        }

        // GitHub digests look like "sha256:abcdef…" — strip the algorithm prefix if present.
        var expected = asset.Sha256Checksum.Trim();
        var colonIdx = expected.IndexOf(':');
        if (colonIdx >= 0)
            expected = expected[(colonIdx + 1)..];
        expected = expected.Trim().ToLowerInvariant();

        await using var stream = File.OpenRead(filePath);
        var actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)).ToLowerInvariant();

        if (!string.Equals(expected, actual, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Checksum verification failed for {asset.Name}: expected {expected}, got {actual}.");
        }

        _logger.LogInformation("SHA256 checksum verified for {Asset}.", asset.Name);
        return actual;
    }

    private static string GetCurrentVersion()
    {
        var attr = Assembly.GetEntryAssembly()
            ?.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        var version = attr?.InformationalVersion ?? "0.0.0";
        // Strip source-link metadata (e.g. "+abc123").
        var plusIdx = version.IndexOf('+');
        return plusIdx >= 0 ? version[..plusIdx] : version;
    }

    private static string GetCurrentPlatform()
    {
        if (OperatingSystem.IsWindows())
            return "win-x64";
        if (OperatingSystem.IsMacOS())
            return "osx-x64";
        return System.Runtime.InteropServices.RuntimeInformation.OSArchitecture switch
        {
            System.Runtime.InteropServices.Architecture.Arm64 => "linux-arm64",
            _ => "linux-x64",
        };
    }

    private static string NormalizeVersion(string tagName)
    {
        var v = tagName.AsSpan().TrimStart('v').TrimStart('V');
        return v.ToString();
    }

    private static bool IsNewerVersion(string current, string latest)
    {
        var (currentBase, currentPre) = SplitPreRelease(current);
        var (latestBase, latestPre) = SplitPreRelease(latest);

        if (!Version.TryParse(currentBase, out var curVer))
            return false;
        if (!Version.TryParse(latestBase, out var latVer))
            return false;

        var cmp = latVer.CompareTo(curVer);
        if (cmp != 0)
            return cmp > 0;

        // Same base version: GA (no pre-release) > pre-release.
        if (string.IsNullOrEmpty(latestPre) && !string.IsNullOrEmpty(currentPre))
            return true;
        if (!string.IsNullOrEmpty(latestPre) && string.IsNullOrEmpty(currentPre))
            return false;

        return string.Compare(latestPre, currentPre, StringComparison.OrdinalIgnoreCase) > 0;
    }

    private static (string Base, string PreRelease) SplitPreRelease(string version)
    {
        var idx = version.IndexOf('-');
        return idx < 0
            ? (version, string.Empty)
            : (version[..idx], version[(idx + 1)..]);
    }

    private static string? InferPlatform(string fileName)
    {
        var lower = fileName.ToLowerInvariant();

        // Only match desktop-client assets — skip server-only tarballs
        // (e.g. "dotnetcloud-0.3.0-linux-x64.tar.gz" vs
        //  "dotnetcloud-desktop-client-linux-x64-0.3.0.tar.gz").
        if (!lower.Contains("desktop-client"))
            return null;

        if (lower.Contains("linux-x64"))
            return "linux-x64";
        if (lower.Contains("linux-arm64"))
            return "linux-arm64";
        if (lower.Contains("win-x64") || lower.Contains("windows"))
            return "win-x64";
        if (lower.Contains("osx-x64") || lower.Contains("macos"))
            return "osx-x64";
        if (lower.Contains("android") || lower.Contains(".apk"))
            return "android";
        return null;
    }
}
