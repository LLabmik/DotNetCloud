using System.CommandLine;
using System.Text.Json;
using DotNetCloud.CLI.Infrastructure;

namespace DotNetCloud.CLI.Commands;

/// <summary>
/// Prints the tail of a running module's own output.
/// </summary>
/// <remarks>
/// Module stdout and stderr go to the server's log sink, which a developer has no channel to; the
/// supervisor keeps the last <c>ModuleOutputTail.LinesPerModule</c> lines in memory and the server
/// exposes them on <c>/dev/modules/{id}/log</c> in the Development environment only. This command is
/// the client for that endpoint, so a failed deploy can be diagnosed without hunting the server log.
/// </remarks>
internal static class ModuleLogCommand
{
    /// <summary>How many lines the server keeps per module; also the option's ceiling.</summary>
    private const int MaxLines = 200;

    /// <summary>Creates the <c>log</c> command.</summary>
    /// <returns>The configured command.</returns>
    public static Command Create()
    {
        var moduleIdArgument = new Argument<string>("module")
        {
            Description = "The module ID whose output to print",
        };
        var linesOption = new Option<int>("--lines")
        {
            Description = $"How many of the most recent lines to print (1-{MaxLines}, default 50)",
            DefaultValueFactory = _ => 50,
        };

        var command = new Command(
            "log",
            "Print the tail of a module's output from the running server (Development only)")
        {
            moduleIdArgument,
            linesOption,
        };
        command.SetAction(parseResult => PrintLogAsync(
            parseResult.GetValue(moduleIdArgument)!, parseResult.GetValue(linesOption)));
        return command;
    }

    private static async Task<int> PrintLogAsync(string moduleId, int lines)
    {
        var baseUrl = ServerEndpoint.ResolveBaseUrl();
        var take = Math.Clamp(lines, 1, MaxLines);

        using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
        {
            BaseAddress = new Uri(baseUrl),
            Timeout = TimeSpan.FromSeconds(10),
        };

        try
        {
            using var response = await client.GetAsync(
                $"/dev/modules/{Uri.EscapeDataString(moduleId)}/log?lines={take}");

            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                ConsoleOutput.WriteError(
                    $"The server has no log endpoint. It exists only when the server runs in the " +
                    $"Development environment; {baseUrl} answered 404.");
                return 1;
            }

            if (!response.IsSuccessStatusCode)
            {
                ConsoleOutput.WriteError(
                    $"The server answered {(int)response.StatusCode} for module '{moduleId}'.");
                return 1;
            }

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var entries = document.RootElement.GetProperty("lines");

            if (entries.GetArrayLength() == 0)
            {
                ConsoleOutput.WriteInfo(
                    $"No output buffered for '{moduleId}'. The supervisor keeps the tail of the " +
                    "process it started, so a module that has not been started shows nothing.");
                return 0;
            }

            foreach (var entry in entries.EnumerateArray())
            {
                var text = entry.GetProperty("text").GetString() ?? string.Empty;
                var isError = string.Equals(
                    entry.GetProperty("stream").GetString(), "stderr", StringComparison.Ordinal);
                Console.WriteLine(isError ? $"  ! {text}" : $"    {text}");
            }

            return 0;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            ConsoleOutput.WriteError(
                $"No DotNetCloud server answered at {baseUrl} ({ex.Message}). The supervisor owns " +
                "module processes, so 'module log' needs a running server.");
            return 1;
        }
    }
}
