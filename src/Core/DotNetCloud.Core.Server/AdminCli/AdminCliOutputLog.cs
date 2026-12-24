using System.Text;

namespace DotNetCloud.Core.Server.AdminCli;

/// <summary>
/// Mirrors cleaned Admin CLI session output to a rotating server-side log file so long-running
/// command output is never lost when the browser ring buffer trims old lines.
/// </summary>
public sealed class AdminCliOutputLog
{
    private const long MaxFileBytes = 10 * 1024 * 1024;
    private const int MaxRotatedFiles = 4;

    private readonly string _directory;
    private readonly object _gate = new();

    public AdminCliOutputLog(AdminCliOptions options)
    {
        var logRoot = !string.IsNullOrWhiteSpace(options.OutputLogDirectory)
            ? options.OutputLogDirectory!
            : Path.Combine(ResolveLogDirectory(), "admin-cli");
        _directory = Path.GetFullPath(logRoot);
    }

    /// <summary>Gets the directory where session logs are written.</summary>
    public string DirectoryPath => _directory;

    /// <summary>Appends cleaned text for a session (best-effort; failures are swallowed).</summary>
    public void Append(Guid sessionId, string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        lock (_gate)
        {
            try
            {
                System.IO.Directory.CreateDirectory(_directory);
                var date = DateTime.UtcNow.ToString("yyyyMMdd");
                var path = Path.Combine(_directory, $"admin-cli-{date}.log");
                if (File.Exists(path) && new FileInfo(path).Length > MaxFileBytes)
                {
                    Rotate(path);
                }

                var isNew = !File.Exists(path);
                File.AppendAllText(path, $"[{sessionId:N}] {text}", Encoding.UTF8);
                if (isNew && !OperatingSystem.IsWindows())
                {
                    try
                    {
                        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    }
                    catch
                    {
                        // Best effort.
                    }
                }
            }
            catch
            {
                // Output logging is best effort; never fail the session.
            }
        }
    }

    private static void Rotate(string path)
    {
        for (var i = MaxRotatedFiles; i >= 1; i--)
        {
            var older = $"{path}.{i}";
            var newer = i == 1 ? path : $"{path}.{i - 1}";
            if (File.Exists(older))
            {
                File.Delete(older);
            }

            if (File.Exists(newer))
            {
                File.Move(newer, older);
            }
        }
    }

    private static string ResolveLogDirectory()
    {
        var configured = Environment.GetEnvironmentVariable("DOTNETCLOUD_LOG_DIR");
        return !string.IsNullOrWhiteSpace(configured)
            ? configured
            : Path.Combine(AppContext.BaseDirectory, "logs");
    }
}
